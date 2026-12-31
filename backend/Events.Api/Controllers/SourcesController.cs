using Events.Api.Auth;
using Events.Api.Contracts;
using Events.Api.Data;
using Events.Api.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Events.Api.Controllers;

// Pages the event bot reads that list events at many venues (see Source). Admins only, reading included.
[ApiController]
[Route("api/sources")]
[Authorize(Policy = AuthPolicies.Admin)]
public class SourcesController(EventsDbContext db, ILogger<SourcesController> logger) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IEnumerable<SourceResponse>>> List(CancellationToken ct)
    {
        var sources = await db.Sources.AsNoTracking().ToListAsync(ct);
        return Ok(sources.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).Select(SourceResponse.From));
    }

    [HttpPost]
    public async Task<ActionResult<SourceResponse>> Create(SourceRequest request, CancellationToken ct)
    {
        var source = new Source { Name = string.Empty };
        if (await ApplyAsync(request, source, ct) is { } problem) return problem;

        db.Sources.Add(source);
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Source {Name} created by {User}", source.Name, CurrentUser());
        return Ok(SourceResponse.From(source));
    }

    [HttpPut("{id:int}")]
    public async Task<ActionResult<SourceResponse>> Update(int id, SourceRequest request, CancellationToken ct)
    {
        var source = await db.Sources.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (source is null) return NotFound();
        if (await ApplyAsync(request, source, ct) is { } problem) return problem;

        await db.SaveChangesAsync(ct);
        logger.LogInformation("Source {Name} updated by {User}", source.Name, CurrentUser());
        return Ok(SourceResponse.From(source));
    }

    // Events already found there stay (waiting ones and ones on the calendar).
    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        var source = await db.Sources.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (source is null) return NotFound();

        db.Sources.Remove(source);
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Source {Name} deleted by {User}", source.Name, CurrentUser());
        return NoContent();
    }

    // Checks the request and copies it to the source; returns the error response instead when something's wrong.
    private async Task<ActionResult?> ApplyAsync(SourceRequest request, Source source, CancellationToken ct)
    {
        var name = request.NormalizedName;
        // The list is small, so names are matched in memory, ignoring case and spacing.
        var others = await db.Sources.AsNoTracking().Where(s => s.Id != source.Id).Select(s => s.Name).ToListAsync(ct);
        if (others.Any(n => EventLimits.SameLocation(n, name)))
        {
            return Conflict(new ProblemDetails { Title = $"There's already a source called {name}." });
        }

        var categories = EventCategories.Clean(request.Categories ?? []);
        var listed = await db.Categories.AsNoTracking().Select(c => c.Name).ToListAsync(ct);
        if (categories.Any(n => !listed.Contains(n)))
        {
            ModelState.AddModelError(string.Empty, "Pick categories from the list.");
            return ValidationProblem(ModelState);
        }

        source.Name = name;
        source.Url = request.Url.Trim();
        source.Categories = string.Join(',', categories);
        return null;
    }

    private string CurrentUser() =>
        User.FindFirst("preferred_username")?.Value ?? User.FindFirst("oid")?.Value ?? "unknown";
}
