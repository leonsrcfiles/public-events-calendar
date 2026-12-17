using Events.Api.Data;
using Microsoft.Extensions.Options;

namespace Events.Api.Services.Bot;

// Starts the event bot once a day at EventBot:DailyRunHour (Seattle time), when DailyEnabled is true.
public class EventBotScheduler(EventBot bot, DatabaseStartup database, IOptionsMonitor<EventBotOptions> options, ILogger<EventBotScheduler> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var wait = UntilNextRun(options.CurrentValue.DailyRunHour);
            try
            {
                await Task.Delay(wait, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            var o = options.CurrentValue;
            if (!o.DailyEnabled) continue;

            try
            {
                await database.EnsureReadyAsync(stoppingToken);
                if (await bot.StartAsync(null, "daily") is null)
                {
                    logger.LogInformation("Event bot: daily check skipped because a check is already running.");
                }
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Event bot: couldn't start the daily check");
            }
        }
    }

    private static TimeSpan UntilNextRun(int hour)
    {
        var now = Seattle.Now;
        var next = DateTime.SpecifyKind(now.Date.AddHours(Math.Clamp(hour, 0, 23)), DateTimeKind.Unspecified);
        if (next <= now) next = next.AddDays(1);
        if (Seattle.Zone.IsInvalidTime(next)) next = next.AddHours(1); // the skipped hour when clocks spring forward

        var wait = TimeZoneInfo.ConvertTimeToUtc(next, Seattle.Zone) - DateTime.UtcNow;
        return wait < TimeSpan.FromMinutes(1) ? TimeSpan.FromMinutes(1) : wait;
    }
}
