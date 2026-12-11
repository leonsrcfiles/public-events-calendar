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
    ClaudeEventReader claude,
    IOptionsMonitor<EventBotOptions> options,
    ILogger<SuggestionsController> logger) : ControllerBase
{
    public const int MaxPastedImages = 4;
    public const int MaxPastedText = 10_000;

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

    // "Paste a post": screenshots and/or caption text (usually from Instagram, which can't be read automatically).
    // Claude reads them; the events found are added as pending suggestions and returned.
    [HttpPost("read")]
    [RequestSizeLimit(30 * 1024 * 1024)]
    public async Task<ActionResult<PasteResponse>> Read(
        [FromForm] string? text, [FromForm] int? locationId, [FromForm] List<IFormFile>? files, CancellationToken ct)
    {
        if (!claude.IsConfigured)
        {
            return Problem(title: "Claude isn't set up yet. Add EventBot:Claude:ApiKey (see docs/EVENT_BOT_SETUP.md).",
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        text = text?.Trim() ?? string.Empty;
        files ??= [];
        if (text.Length == 0 && files.Count == 0) return Invalid("Paste a screenshot or some text first.");
        if (text.Length > MaxPastedText) return Invalid($"The text can be up to {MaxPastedText:N0} characters.");
        if (files.Count > MaxPastedImages) return Invalid($"Paste up to {MaxPastedImages} images at a time.");

        var pasted = new List<PostImage>();
        foreach (var file in files)
        {
            if (file.Length == 0 || file.Length > EventBot.MaxImageBytes) return Invalid("Each image can be up to 5 MB.");
            using var stream = new MemoryStream();
            await file.CopyToAsync(stream, ct);
            var bytes = stream.ToArray();
            var mediaType = EventImages.MediaTypeOf(bytes);
            if (mediaType is null) return Invalid("Images must be JPEG, PNG, GIF or WebP.");
            pasted.Add(new PostImage(bytes, mediaType));
        }

        Location? location = null;
        if (locationId is not null)
        {
            location = await db.Locations.AsNoTracking().FirstOrDefaultAsync(l => l.Id == locationId, ct);
            if (location is null) return Invalid("That location wasn't found.");
        }

        var builder = await SuggestionBuilder.CreateAsync(db, images, options.CurrentValue.MaxDaysAhead, includeDismissed: false, ct);
        IReadOnlyList<FoundEvent> found;
        try
        {
            found = await claude.ReadAsync(new PostToRead(
                location, string.Empty, Pasted: true, text, pasted, builder.Categories,
                builder.Locations.Select(l => l.Name).ToList(), builder.Today), ct);
        }
        catch (ClaudeException ex)
        {
            return Problem(title: ex.Message, statusCode: StatusCodes.Status502BadGateway);
        }
        catch (HttpRequestException)
        {
            return Problem(title: "Couldn't reach Claude. Try again in a minute.", statusCode: StatusCodes.Status502BadGateway);
        }

        var result = await builder.AddAsync(found, pasted, location, string.Empty, "paste", ct);
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Pasted post read by {User}: {Found} found, {Added} added", CurrentUser(), found.Count, result.Added.Count);

        return Ok(new PasteResponse(found.Count, result.Added.Select(SuggestionResponse.From), result.Duplicates, result.OutOfRange));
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

    private ActionResult Invalid(string message)
    {
        ModelState.AddModelError(string.Empty, message);
        return ValidationProblem(ModelState);
    }

    private string CurrentUser() =>
        User.FindFirst("preferred_username")?.Value ?? User.FindFirst("oid")?.Value ?? "unknown";
}
