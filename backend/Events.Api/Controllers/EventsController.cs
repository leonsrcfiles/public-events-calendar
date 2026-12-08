using Events.Api.Auth;
using Events.Api.Contracts;
using Events.Api.Data;
using Events.Api.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Events.Api.Controllers;

[ApiController]
[Route("api/events")]
public class EventsController(EventsDbContext db, ILogger<EventsController> logger) : ControllerBase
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

        request.ApplyTo(e);
        e.UpdatedUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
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
        logger.LogInformation("Event {EventId} deleted by {User}", id, CurrentUser());

        return NoContent();
    }

    private string CurrentUser() =>
        User.FindFirst("preferred_username")?.Value ?? User.FindFirst("oid")?.Value ?? "unknown";
}
