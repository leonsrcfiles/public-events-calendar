using Events.Api.Auth;
using Events.Api.Contracts;
using Events.Api.Data;
using Events.Api.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Events.Api.Controllers;

// The neighborhoods a location can be in. Managed by admins under Locations; not shown to visitors yet.
[ApiController]
[Route("api/neighborhoods")]
public class NeighborhoodsController(EventsDbContext db, ILogger<NeighborhoodsController> logger) : ControllerBase
{
    // Public (like categories and locations), sorted by name.
    [HttpGet]
    [AllowAnonymous]
    public async Task<ActionResult<IEnumerable<NeighborhoodResponse>>> List(CancellationToken ct)
    {
        var neighborhoods = await db.Neighborhoods.AsNoTracking().ToListAsync(ct);
        return Ok(neighborhoods.OrderBy(n => n.Name, StringComparer.OrdinalIgnoreCase).Select(NeighborhoodResponse.From));
    }

    [HttpPost]
    [Authorize(Policy = AuthPolicies.Admin)]
    public async Task<ActionResult<NeighborhoodResponse>> Create(NeighborhoodRequest request, CancellationToken ct)
    {
        var name = request.NormalizedName;
        if (await FindByNameAsync(name, ct) is not null)
        {
            return Conflict(new ProblemDetails { Title = $"There's already a neighborhood called {name}." });
        }

        var neighborhood = new Neighborhood { Name = name };
        db.Neighborhoods.Add(neighborhood);
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Neighborhood {Name} created by {User}", name, CurrentUser());
        return Ok(NeighborhoodResponse.From(neighborhood));
    }

    // Rename: locations in the neighborhood follow the new name.
    [HttpPut("{id:int}")]
    [Authorize(Policy = AuthPolicies.Admin)]
    public async Task<ActionResult<NeighborhoodResponse>> Update(int id, NeighborhoodRequest request, CancellationToken ct)
    {
        var neighborhood = await db.Neighborhoods.FirstOrDefaultAsync(n => n.Id == id, ct);
        if (neighborhood is null) return NotFound();

        var name = request.NormalizedName;
        var existing = await FindByNameAsync(name, ct);
        if (existing is not null && existing.Id != id)
        {
            return Conflict(new ProblemDetails { Title = $"There's already a neighborhood called {name}." });
        }

        var oldName = neighborhood.Name;
        foreach (var l in await LocationsInAsync(oldName, ct)) l.Neighborhood = name;
        neighborhood.Name = name;
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Neighborhood {OldName} renamed to {Name} by {User}", oldName, name, CurrentUser());
        return Ok(NeighborhoodResponse.From(neighborhood));
    }

    // Delete: its locations are kept, without a neighborhood.
    [HttpDelete("{id:int}")]
    [Authorize(Policy = AuthPolicies.Admin)]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        var neighborhood = await db.Neighborhoods.FirstOrDefaultAsync(n => n.Id == id, ct);
        if (neighborhood is null) return NotFound();

        var locations = await LocationsInAsync(neighborhood.Name, ct);
        foreach (var l in locations) l.Neighborhood = string.Empty;
        db.Neighborhoods.Remove(neighborhood);
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Neighborhood {Name} deleted by {User} ({Count} locations cleared)",
            neighborhood.Name, CurrentUser(), locations.Count);
        return NoContent();
    }

    // The lists are small, so names are matched in memory, ignoring case and spacing.
    private async Task<Neighborhood?> FindByNameAsync(string name, CancellationToken ct) =>
        (await db.Neighborhoods.ToListAsync(ct)).FirstOrDefault(n => EventLimits.SameLocation(n.Name, name));

    private async Task<List<Location>> LocationsInAsync(string name, CancellationToken ct) =>
        (await db.Locations.Where(l => l.Neighborhood != "").ToListAsync(ct))
            .Where(l => EventLimits.SameLocation(l.Neighborhood, name))
            .ToList();

    private string CurrentUser() =>
        User.FindFirst("preferred_username")?.Value ?? User.FindFirst("oid")?.Value ?? "unknown";
}
