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
        return Ok(pending.Select(SuggestionResponse.From));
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
