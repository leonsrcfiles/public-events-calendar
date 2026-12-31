using Events.Api.Auth;
using Events.Api.Contracts;
using Events.Api.Data;
using Events.Api.Models;
using Events.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Events.Api.Controllers;

[ApiController]
[Route("api/events")]
public class EventsController(EventsDbContext db, EventImages images, ILogger<EventsController> logger) : ControllerBase
{
    // Public: anyone can read events.
    [HttpGet]
    [AllowAnonymous]
    public async Task<ActionResult<IEnumerable<EventResponse>>> List(
        [FromQuery] DateTime? from, [FromQuery] DateTime? to, CancellationToken ct)
    {
        var query = db.Events.AsNoTracking();
        if (from is not null)
        {
            // Repeating events are always sent: their later dates are worked out by the client.
            query = query.Where(e => e.Recurrence != "" || (e.End ?? e.Start) >= from);
        }
        if (to is not null)
        {
            query = query.Where(e => e.Start < to);
        }

        var events = await query.OrderBy(e => e.Start).Take(1000).ToListAsync(ct);
        return Ok(events.Select(EventResponse.From));
    }

    [HttpGet("{id:guid}")]
    [AllowAnonymous]
    public async Task<ActionResult<EventResponse>> Get(Guid id, CancellationToken ct)
    {
        var e = await db.Events.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        return e is null ? NotFound() : Ok(EventResponse.From(e));
    }

    // Admin only.
    [HttpPost]
    [Authorize(Policy = AuthPolicies.Admin)]
    public async Task<ActionResult<EventResponse>> Create(EventRequest request, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var e = new CalendarEvent { Id = Guid.NewGuid(), Title = string.Empty, CreatedUtc = now, UpdatedUtc = now };
        request.ApplyTo(e);
        if (await UnlistedCategory(e, Array.Empty<string>(), ct) is { } unlisted)
        {
            return CategoryNotListed(unlisted);
        }
        if (!await ImageExistsAsync(e.Image, ct))
        {
            return ImageMissing();
        }

        db.Events.Add(e);
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Event {EventId} created by {User}", e.Id, CurrentUser());

        return CreatedAtAction(nameof(Get), new { id = e.Id }, EventResponse.From(e));
    }

    [HttpPut("{id:guid}")]
    [Authorize(Policy = AuthPolicies.Admin)]
    public async Task<ActionResult<EventResponse>> Update(Guid id, EventRequest request, CancellationToken ct)
    {
        var e = await db.Events.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null)
        {
            return NotFound();
        }

        var previousCategories = EventCategories.Of(e);
        var previousImage = e.Image;
        request.ApplyTo(e);
        if (await UnlistedCategory(e, previousCategories, ct) is { } unlisted)
        {
            return CategoryNotListed(unlisted);
        }
        if (e.Image != previousImage && !await ImageExistsAsync(e.Image, ct))
        {
            return ImageMissing();
        }
        e.UpdatedUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        if (e.Image != previousImage) await DeleteImageIfUnused(previousImage, ct);
        logger.LogInformation("Event {EventId} updated by {User}", e.Id, CurrentUser());

        return Ok(EventResponse.From(e));
    }

    // Repeating event: leave one date out ("not this week").
    [HttpPost("{id:guid}/skip")]
    [Authorize(Policy = AuthPolicies.Admin)]
    public async Task<ActionResult<EventResponse>> Skip(Guid id, OccurrenceRequest request, CancellationToken ct)
    {
        var e = await db.Events.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return NotFound();
        if (FindDate(e, request.Date) is not { } date) return NotADate();

        if (!SkipDate(e, date))
        {
            ModelState.AddModelError(nameof(request.Date), "That's the only date left. Delete the event instead.");
            return ValidationProblem(ModelState);
        }
        e.UpdatedUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Event {EventId}: {Date} skipped by {User}", e.Id, date, CurrentUser());

        return Ok(EventResponse.From(e));
    }

    // Repeating event: change one date on its own. The series skips that date and a one-off event with the
    // admin's changes takes its place.
    [HttpPost("{id:guid}/dates/{date}")]
    [Authorize(Policy = AuthPolicies.Admin)]
    public async Task<ActionResult<DetachResponse>> Detach(Guid id, string date, EventRequest request, CancellationToken ct)
    {
        var series = await db.Events.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (series is null) return NotFound();
        if (FindDate(series, date) is not { } day) return NotADate();

        var now = DateTime.UtcNow;
        var e = new CalendarEvent { Id = Guid.NewGuid(), Title = string.Empty, CreatedUtc = now, UpdatedUtc = now };
        request.Recurrence = null;
        request.ExcludedDates = null;
        request.ApplyTo(e);
        if (await UnlistedCategory(e, EventCategories.Of(series), ct) is { } unlisted)
        {
            return CategoryNotListed(unlisted);
        }
        if (!await ImageExistsAsync(e.Image, ct))
        {
            return ImageMissing();
        }

        var removed = !SkipDate(series, day);
        if (removed)
        {
            // It was the series' last date: the one-off simply replaces it.
            db.Events.Remove(series);
        }
        else
        {
            series.UpdatedUtc = now;
        }
        db.Events.Add(e);
        await db.SaveChangesAsync(ct);
        if (removed) await DeleteImageIfUnused(series.Image, ct);
        logger.LogInformation("Event {EventId}: {Date} changed on its own as {NewId} by {User}", id, day, e.Id, CurrentUser());

        return Ok(new DetachResponse(removed ? null : EventResponse.From(series), EventResponse.From(e)));
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Policy = AuthPolicies.Admin)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var e = await db.Events.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null)
        {
            return NotFound();
        }

        db.Events.Remove(e);
        await db.SaveChangesAsync(ct);
        await DeleteImageIfUnused(e.Image, ct);
        logger.LogInformation("Event {EventId} deleted by {User}", id, CurrentUser());

        return NoContent();
    }

    // An event's category must be one of the managed categories (or empty). An event that already
    // had a category that isn't listed can keep it, so editing other fields still works.
    // Returns the first of the event's categories that isn't allowed, or null when they're all fine.
    private async Task<string?> UnlistedCategory(CalendarEvent e, IReadOnlyCollection<string> previous, CancellationToken ct)
    {
        var names = EventCategories.Of(e);
        if (names.Count == 0) return null;
        var listed = await db.Categories.Select(c => c.Name).ToListAsync(ct);
        return names.FirstOrDefault(n => !listed.Contains(n) && !previous.Contains(n));
    }

    private ActionResult CategoryNotListed(string category)
    {
        ModelState.AddModelError("Category", $"{category} isn't in the category list. Add it under Categories first.");
        return ValidationProblem(ModelState);
    }

    // The date, if it's one of this repeating event's dates.
    private static DateOnly? FindDate(CalendarEvent e, string? value)
    {
        if (e.Recurrence.Length == 0 || !Series.TryParseDate(value, out var date)) return null;
        return Series.Occurrences(e.Start, e.End, e.Recurrence, e.ExcludedDates, date, date).Any() ? date : null;
    }

    private ActionResult NotADate()
    {
        ModelState.AddModelError("Date", "That isn't one of this event's dates.");
        return ValidationProblem(ModelState);
    }

    // Leaves a date out of a series. Skipping the first date moves the start on to the next one.
    // Returns false when it's the series' last date (nothing is changed then).
    private static bool SkipDate(CalendarEvent e, DateOnly date)
    {
        var skipped = Series.ParseDates(e.ExcludedDates);
        skipped.Add(date);
        var text = Series.FormatDates(skipped);

        if (date == DateOnly.FromDateTime(e.Start))
        {
            var start = e.Start;
            var end = e.End;
            var rule = e.Recurrence;
            if (!Series.TryMoveTo(date, ref start, ref end, ref rule, text)) return false;
            var first = DateOnly.FromDateTime(start);
            e.Start = start;
            e.End = end;
            e.Recurrence = rule;
            e.ExcludedDates = Series.FormatDates(skipped.Where(d => d > first));
            return true;
        }

        // A later date: the first date is still there, so something is always left.
        e.ExcludedDates = text;
        return true;
    }

    private async Task<bool> ImageExistsAsync(string image, CancellationToken ct) =>
        image.Length == 0 || await images.ExistsAsync(image, ct);

    private ActionResult ImageMissing()
    {
        ModelState.AddModelError("Image", "That image wasn't found. Please upload it again.");
        return ValidationProblem(ModelState);
    }

    // Remove an image file once no event shows it any more.
    private async Task DeleteImageIfUnused(string image, CancellationToken ct)
    {
        if (image.Length == 0
            || await db.Events.AnyAsync(x => x.Image == image, ct)
            || await db.EventSuggestions.AnyAsync(x => x.Image == image && x.Status == SuggestionStatus.Pending, ct)) return;
        try
        {
            await images.DeleteAsync(image, ct);
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or Azure.RequestFailedException)
        {
            logger.LogWarning(ex, "Couldn't delete image {Image}", image);
        }
    }

    private string CurrentUser() =>
        User.FindFirst("preferred_username")?.Value ?? User.FindFirst("oid")?.Value ?? "unknown";
}
