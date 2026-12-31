using Events.Api.Auth;
using Events.Api.Contracts;
using Events.Api.Data;
using Events.Api.Models;
using Events.Api.Services.Bot;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Events.Api.Controllers;

// The event bot: start a check now, and see how the last one went.
[ApiController]
[Route("api/bot")]
[Authorize(Policy = AuthPolicies.Admin)]
public class BotController(
    EventsDbContext db,
    EventBot bot,
    InstagramClient instagram,
    IOptionsMonitor<EventBotOptions> options,
    ILogger<BotController> logger) : ControllerBase
{
    [HttpGet("status")]
    public async Task<ActionResult<BotStatusResponse>> Status(CancellationToken ct)
    {
        var last = await db.BotRuns.AsNoTracking().OrderByDescending(r => r.Id).FirstOrDefaultAsync(ct);
        var pending = await db.EventSuggestions.CountAsync(s => s.Status == SuggestionStatus.Pending, ct);
        var o = options.CurrentValue;
        return new BotStatusResponse(
            bot.IsRunning,
            instagram.IsConfigured,
            o.DailyEnabled,
            o.DailyRunHour,
            pending,
            last is null ? null : BotRunResponse.From(last));
    }

    // Starts a check in the background; poll GET /api/bot/status to follow it.
    [HttpPost("run")]
    public async Task<ActionResult<BotRunResponse>> Run(BotRunRequest request, CancellationToken ct)
    {
        if (request.LocationId is { } id && !await db.Locations.AnyAsync(l => l.Id == id, ct))
        {
            return NotFound();
        }
        if (request.SourceId is { } sourceId && !await db.Sources.AnyAsync(s => s.Id == sourceId, ct))
        {
            return NotFound();
        }

        var run = await bot.StartAsync(request.LocationId, "manual", request.IncludeDismissed, request.SourceId);
        if (run is null) return Conflict(new ProblemDetails { Title = "The bot is already checking. Wait for it to finish." });
        logger.LogInformation("Event bot run {RunId} (\"Check now\": {Scope}) started by {User}", run.Id, run.Scope,
            User.FindFirst("preferred_username")?.Value ?? User.FindFirst("oid")?.Value ?? "unknown");
        return Accepted(BotRunResponse.From(run));
    }
}
