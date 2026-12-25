using Events.Api.Auth;
using Events.Api.Contracts;
using Events.Api.Data;
using Events.Api.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Events.Api.Controllers;

// The taglines shown under the banner title (one picked at random per visitor; see frontend/src/taglines.ts).
// Visitors read them from the public snapshot (data/taglines.json); this API is for admins and as a fallback.
[ApiController]
[Route("api/taglines")]
public class TaglinesController(EventsDbContext db, ILogger<TaglinesController> logger) : ControllerBase
{
    [HttpGet]
    [AllowAnonymous]
    public async Task<ActionResult<IEnumerable<TaglineResponse>>> List(CancellationToken ct)
    {
        var taglines = await db.Taglines.AsNoTracking().OrderBy(t => t.Id).ToListAsync(ct);
        return Ok(taglines.Select(TaglineResponse.From));
    }

    [HttpPost]
    [Authorize(Policy = AuthPolicies.Admin)]
    public async Task<ActionResult<TaglineResponse>> Create(TaglineRequest request, CancellationToken ct)
    {
        var tagline = new Tagline { Text = request.NormalizedText };
        db.Taglines.Add(tagline);
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Tagline {Id} added by {User}: {Text}", tagline.Id, CurrentUser(), tagline.Text);
        return Ok(TaglineResponse.From(tagline));
    }

    [HttpPut("{id:int}")]
    [Authorize(Policy = AuthPolicies.Admin)]
    public async Task<ActionResult<TaglineResponse>> Update(int id, TaglineRequest request, CancellationToken ct)
    {
        var tagline = await db.Taglines.FirstOrDefaultAsync(t => t.Id == id, ct);
        if (tagline is null) return NotFound();
        tagline.Text = request.NormalizedText;
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Tagline {Id} changed by {User}: {Text}", id, CurrentUser(), tagline.Text);
        return Ok(TaglineResponse.From(tagline));
    }

    [HttpDelete("{id:int}")]
    [Authorize(Policy = AuthPolicies.Admin)]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        var tagline = await db.Taglines.FirstOrDefaultAsync(t => t.Id == id, ct);
        if (tagline is null) return NotFound();
        db.Taglines.Remove(tagline);
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Tagline {Id} deleted by {User}", id, CurrentUser());
        return NoContent();
    }

    private string CurrentUser() =>
        User.FindFirst("preferred_username")?.Value ?? User.FindFirst("oid")?.Value ?? "unknown";
}
