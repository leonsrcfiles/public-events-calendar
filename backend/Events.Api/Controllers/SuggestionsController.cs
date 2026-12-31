using Events.Api.Auth;
using Events.Api.Contracts;
using Events.Api.Data;
using Events.Api.Models;
using Events.Api.Services;
using Events.Api.Services.Bot;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Events.Api.Controllers;

// Events the bot found, waiting for an admin. Nothing here is public.
[ApiController]
[Route("api/suggestions")]
[Authorize(Policy = AuthPolicies.Admin)]
public class SuggestionsController(
    EventsDbContext db,
    EventImages images,
    ILogger<SuggestionsController> logger) : ControllerBase
{
    // Pending suggestions, soonest first.
    [HttpGet]
    public async Task<ActionResult<IEnumerable<SuggestionResponse>>> List(CancellationToken ct)
    {
        var pending = await db.EventSuggestions.AsNoTracking()
            .Where(s => s.Status == SuggestionStatus.Pending)
            .OrderBy(s => s.Start)
            .Take(500)
            .ToListAsync(ct);
        var sources = await db.Sources.AsNoTracking().ToDictionaryAsync(s => s.Id, ct);
        return Ok(pending.Select(s => SuggestionResponse.From(s, s.SourceId is { } id ? sources.GetValueOrDefault(id) : null)));
    }

    // Adds the event (as the admin edited it in the event form) to the calendar and marks the suggestion done.
    [HttpPost("{id:guid}/approve")]
    public async Task<ActionResult<EventResponse>> Approve(Guid id, EventRequest request, CancellationToken ct)
    {
        var suggestion = await db.EventSuggestions.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (suggestion is null) return NotFound();
        if (suggestion.Status != SuggestionStatus.Pending)
        {
            return Conflict(new ProblemDetails { Title = "This event was already added or dismissed." });
        }

        var now = DateTime.UtcNow;
        var e = new CalendarEvent { Id = Guid.NewGuid(), Title = string.Empty, CreatedUtc = now, UpdatedUtc = now };
        request.ApplyTo(e);
        var listed = await db.Categories.Select(c => c.Name).ToListAsync(ct);
        if (EventCategories.Of(e).FirstOrDefault(n => !listed.Contains(n)) is { } unlisted)
        {
            ModelState.AddModelError("Category", $"{unlisted} isn't in the category list. Add it under Categories first.");
            return ValidationProblem(ModelState);
        }
        if (e.Image.Length > 0 && !await images.ExistsAsync(e.Image, ct))
        {
            ModelState.AddModelError("Image", "That image wasn't found. Please upload it again.");
            return ValidationProblem(ModelState);
        }

        db.Events.Add(e);
        suggestion.Status = SuggestionStatus.Approved;
        suggestion.EventId = e.Id;
        suggestion.ReviewedUtc = now;
        await db.SaveChangesAsync(ct);

        // The admin may have swapped the flyer for another image.
        if (suggestion.Image != e.Image) await ImageCleanup.DeleteIfUnusedAsync(db, images, suggestion.Image, logger, ct);
        logger.LogInformation("Suggestion {SuggestionId} added as event {EventId} by {User}", id, e.Id, CurrentUser());

        return Ok(EventResponse.From(e));
    }

    // "Add all": adds the given suggestions that are still pending to the calendar as they are, in one save. Each gets the
    // categories the event form would have filled in: the bot's pick (it colors the event), its source's and its location's.
    [HttpPost("approve")]
    public async Task<ActionResult<ApproveManyResponse>> ApproveMany(ApproveManyRequest request, CancellationToken ct)
    {
        var ids = request.Ids.Distinct().ToList();
        if (ids.Count == 0) return Ok(new ApproveManyResponse([]));

        var pending = await db.EventSuggestions
            .Where(s => ids.Contains(s.Id) && s.Status == SuggestionStatus.Pending)
            .OrderBy(s => s.Start)
            .ToListAsync(ct);
        var colors = await db.Categories.AsNoTracking().ToDictionaryAsync(c => c.Name, c => c.Color, ct);
        var sources = await db.Sources.AsNoTracking().ToDictionaryAsync(s => s.Id, ct);
        var locations = await db.Locations.AsNoTracking().ToListAsync(ct);
        var now = DateTime.UtcNow;
        var added = new List<CalendarEvent>();

        foreach (var s in pending)
        {
            var source = s.SourceId is { } sourceId ? sources.GetValueOrDefault(sourceId) : null;
            var location = locations.FirstOrDefault(l => EventLimits.SameLocation(l.Name, s.Location));
            var categories = EventCategories
                .Combine(s.Category, EventCategories.Parse(source?.Categories).Concat(EventCategories.Parse(location?.Categories)))
                .Where(colors.ContainsKey)
                .Take(EventCategories.MaxPerEvent)
                .ToList();

            var e = new CalendarEvent { Id = Guid.NewGuid(), Title = string.Empty, CreatedUtc = now, UpdatedUtc = now };
            new EventRequest
            {
                Title = s.Title,
                Description = s.Description,
                Location = s.Location,
                Category = categories.FirstOrDefault(),
                Categories = categories,
                Image = s.Image,
                Link = SuggestionBuilder.EventLinkOf(s),
                Start = s.Start,
                End = s.End,
                TimeUnknown = s.TimeUnknown,
                Color = categories.Count > 0 ? colors[categories[0]] : "#ffffff",
                Recurrence = s.Recurrence,
            }.ApplyTo(e);

            db.Events.Add(e);
            added.Add(e);
            s.Status = SuggestionStatus.Approved;
            s.EventId = e.Id;
            s.ReviewedUtc = now;
        }
        await db.SaveChangesAsync(ct);
        logger.LogInformation("{Count} suggestions added to the calendar at once by {User}", added.Count, CurrentUser());

        return Ok(new ApproveManyResponse(added.Select(EventResponse.From).ToList()));
    }

    // Not an event (or not wanted). It's kept as dismissed so the bot won't suggest it again.
    [HttpPost("{id:guid}/dismiss")]
    public async Task<IActionResult> Dismiss(Guid id, CancellationToken ct)
    {
        var suggestion = await db.EventSuggestions.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (suggestion is null) return NotFound();
        if (suggestion.Status != SuggestionStatus.Pending) return NoContent();

        suggestion.Status = SuggestionStatus.Dismissed;
        suggestion.ReviewedUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await ImageCleanup.DeleteIfUnusedAsync(db, images, suggestion.Image, logger, ct);
        logger.LogInformation("Suggestion {SuggestionId} ({Title}) dismissed by {User}", id, suggestion.Title, CurrentUser());

        return NoContent();
    }

    // "Dismiss all": dismisses the given suggestions that are still pending, in one save. Kept as dismissed like single
    // dismisses, so the bot won't suggest them again (unless a check includes dismissed ones).
    [HttpPost("dismiss")]
    public async Task<ActionResult<DismissManyResponse>> DismissMany(DismissManyRequest request, CancellationToken ct)
    {
        var ids = request.Ids.Distinct().ToList();
        if (ids.Count == 0) return Ok(new DismissManyResponse(0));

        var pending = await db.EventSuggestions
            .Where(s => ids.Contains(s.Id) && s.Status == SuggestionStatus.Pending)
            .ToListAsync(ct);
        var now = DateTime.UtcNow;
        foreach (var s in pending)
        {
            s.Status = SuggestionStatus.Dismissed;
            s.ReviewedUtc = now;
        }
        await db.SaveChangesAsync(ct);

        foreach (var image in pending.Select(s => s.Image).Where(i => i.Length > 0).Distinct())
        {
            await ImageCleanup.DeleteIfUnusedAsync(db, images, image, logger, ct);
        }
        logger.LogInformation("{Count} suggestions dismissed at once by {User}", pending.Count, CurrentUser());
        return Ok(new DismissManyResponse(pending.Count));
    }

    private string CurrentUser() =>
        User.FindFirst("preferred_username")?.Value ?? User.FindFirst("oid")?.Value ?? "unknown";
}
