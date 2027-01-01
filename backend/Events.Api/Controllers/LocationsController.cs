using Events.Api.Auth;
using Events.Api.Contracts;
using Events.Api.Data;
using Events.Api.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Events.Api.Controllers;

[ApiController]
[Route("api/locations")]
public class LocationsController(EventsDbContext db, ILogger<LocationsController> logger) : ControllerBase
{
    // Public: the site shows location names and links. Sorted by name.
    [HttpGet]
    [AllowAnonymous]
    public async Task<ActionResult<IEnumerable<LocationResponse>>> List(CancellationToken ct)
    {
        var locations = await db.Locations.AsNoTracking().ToListAsync(ct);
        return Ok(locations.OrderBy(l => EventLimits.LocationSortKey(l.Name), StringComparer.OrdinalIgnoreCase).Select(LocationResponse.From));
    }

    [HttpPost]
    [Authorize(Policy = AuthPolicies.Admin)]
    public async Task<ActionResult<LocationResponse>> Create(LocationRequest request, CancellationToken ct)
    {
        var location = new Location { Name = string.Empty };
        request.ApplyTo(location);
        if (await FindByNameAsync(location.Name, ct) is not null)
        {
            return Conflict(new ProblemDetails { Title = $"There's already a location called {location.Name}." });
        }
        var neighborhood = await ListedNeighborhoodAsync(request.Neighborhood, string.Empty, ct);
        if (neighborhood is null) return BadRequestMessage("Pick a neighborhood from the list.");
        location.Neighborhood = neighborhood;
        var categories = await ListedCategoriesAsync(request.Categories, string.Empty, ct);
        if (categories is null) return BadRequestMessage("Pick categories from the list.");
        location.Categories = categories;

        db.Locations.Add(location);
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Location {Name} created by {User}", location.Name, CurrentUser());

        return Ok(LocationResponse.From(location));
    }

    // Edit name, address and link. Events at the location follow a new name.
    [HttpPut("{id:int}")]
    [Authorize(Policy = AuthPolicies.Admin)]
    public async Task<ActionResult<LocationResponse>> Update(int id, LocationRequest request, CancellationToken ct)
    {
        var location = await db.Locations.FirstOrDefaultAsync(l => l.Id == id, ct);
        if (location is null) return NotFound();

        var oldName = location.Name;
        var newName = EventLimits.NormalizeLocation(request.Name);
        var existing = await FindByNameAsync(newName, ct);
        if (existing is not null && existing.Id != id)
        {
            return Conflict(new ProblemDetails { Title = $"There's already a location called {newName}. Merge them instead." });
        }

        if (newName != oldName)
        {
            foreach (var e in await EventsAtAsync(oldName, ct))
            {
                e.Location = newName;
                e.UpdatedUtc = DateTime.UtcNow;
            }
        }

        var neighborhood = await ListedNeighborhoodAsync(request.Neighborhood, location.Neighborhood, ct);
        if (neighborhood is null) return BadRequestMessage("Pick a neighborhood from the list.");
        var categories = await ListedCategoriesAsync(request.Categories, location.Categories, ct);
        if (categories is null) return BadRequestMessage("Pick categories from the list.");

        request.ApplyTo(location);
        location.Neighborhood = neighborhood;
        location.Categories = categories;
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Location {OldName} updated ({Name}) by {User}", oldName, newName, CurrentUser());

        return Ok(LocationResponse.From(location));
    }

    [HttpPost("merge")]
    [Authorize(Policy = AuthPolicies.Admin)]
    public async Task<ActionResult<LocationResponse>> Merge(LocationMergeRequest request, CancellationToken ct)
    {
        var target = await db.Locations.FirstOrDefaultAsync(l => l.Id == request.Into, ct);
        if (target is null) return NotFound();

        var from = EventLimits.NormalizeLocation(request.From);
        var source = await FindByNameAsync(from, ct);
        if (source?.Id == target.Id) return BadRequestMessage("Pick a different location to merge into.");

        var events = await EventsAtAsync(from, ct);
        foreach (var e in events)
        {
            e.Location = target.Name;
            e.UpdatedUtc = DateTime.UtcNow;
        }
        // Don't lose what the admin wrote about it when the other one has no text.
        if (source is not null && target.About.Length == 0) target.About = source.About;
        if (source is not null) db.Locations.Remove(source);

        await db.SaveChangesAsync(ct);
        logger.LogInformation("Location {From} merged into {Into} ({Count} events) by {User}",
            from, target.Name, events.Count, CurrentUser());

        return Ok(LocationResponse.From(target));
    }

    // Events at a deleted location keep its name as plain text (shown as "not in the list" to admins).
    [HttpDelete("{id:int}")]
    [Authorize(Policy = AuthPolicies.Admin)]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        var location = await db.Locations.FirstOrDefaultAsync(l => l.Id == id, ct);
        if (location is null) return NotFound();

        db.Locations.Remove(location);
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Location {Name} deleted by {User}", location.Name, CurrentUser());

        return NoContent();
    }

    // The neighborhood to save: the listed spelling of the one asked for, '' for none, the saved one when the request
    // has none (older clients), or null when it isn't in the list.
    private async Task<string?> ListedNeighborhoodAsync(string? requested, string saved, CancellationToken ct)
    {
        if (requested is null) return saved;
        var name = EventLimits.NormalizeLocation(requested);
        if (name.Length == 0) return string.Empty;
        var listed = await db.Neighborhoods.AsNoTracking().Select(n => n.Name).ToListAsync(ct);
        return listed.FirstOrDefault(n => EventLimits.SameLocation(n, name));
    }

    // The categories to save, comma-separated: the saved ones when the request has none (older clients), or null when
    // one isn't in the category list. Events already at the location aren't changed.
    private async Task<string?> ListedCategoriesAsync(List<string>? requested, string saved, CancellationToken ct)
    {
        if (requested is null) return saved;
        var names = EventCategories.Clean(requested);
        if (names.Count == 0) return string.Empty;
        var listed = await db.Categories.AsNoTracking().Select(c => c.Name).ToListAsync(ct);
        return names.All(n => listed.Contains(n)) ? string.Join(',', names) : null;
    }

    // The list is small, so match names in memory (ignoring case) rather than relying on database collation.
    private async Task<Location?> FindByNameAsync(string name, CancellationToken ct) =>
        (await db.Locations.ToListAsync(ct)).FirstOrDefault(l => EventLimits.SameLocation(l.Name, name));

    private async Task<List<CalendarEvent>> EventsAtAsync(string name, CancellationToken ct) =>
        (await db.Events.Where(e => e.Location != "").ToListAsync(ct))
            .Where(e => EventLimits.SameLocation(e.Location, name))
            .ToList();

    private ActionResult BadRequestMessage(string message)
    {
        ModelState.AddModelError(string.Empty, message);
        return ValidationProblem(ModelState);
    }

    private string CurrentUser() =>
        User.FindFirst("preferred_username")?.Value ?? User.FindFirst("oid")?.Value ?? "unknown";
}
