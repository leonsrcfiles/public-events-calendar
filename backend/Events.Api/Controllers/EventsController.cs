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
            query = query.Where(e => (e.End ?? e.Start) >= from);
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
        if (!await IsAllowedCategory(e.Category, null, ct))
        {
            return CategoryNotListed(e.Category);
        }
        if (!ImageExists(e.Image))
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

        var previousCategory = e.Category;
        var previousImage = e.Image;
        request.ApplyTo(e);
        if (!await IsAllowedCategory(e.Category, previousCategory, ct))
        {
            return CategoryNotListed(e.Category);
        }
        if (e.Image != previousImage && !ImageExists(e.Image))
        {
            return ImageMissing();
        }
        e.UpdatedUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        if (e.Image != previousImage) await DeleteImageIfUnused(previousImage, ct);
        logger.LogInformation("Event {EventId} updated by {User}", e.Id, CurrentUser());

        return Ok(EventResponse.From(e));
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
    private async Task<bool> IsAllowedCategory(string category, string? previous, CancellationToken ct) =>
        category.Length == 0 || category == previous || await db.Categories.AnyAsync(c => c.Name == category, ct);

    private ActionResult CategoryNotListed(string category)
    {
        ModelState.AddModelError("Category", $"{category} isn't in the category list. Add it under Categories first.");
        return ValidationProblem(ModelState);
    }

    private bool ImageExists(string image) => image.Length == 0 || images.Exists(image);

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
            images.Delete(image);
        }
        catch (IOException ex)
        {
            logger.LogWarning(ex, "Couldn't delete image {Image}", image);
        }
    }

    private string CurrentUser() =>
        User.FindFirst("preferred_username")?.Value ?? User.FindFirst("oid")?.Value ?? "unknown";
}
