using Events.Api.Data;
using Events.Api.Models;
using Events.Api.Services.Bot;
using Microsoft.EntityFrameworkCore;

namespace Events.Api.Services;

// Deletes events that were over more than a month ago, with their images, so the calendar and the files visitors
// download don't keep growing.
//
// There's no timer: it runs when an admin comes by (at most once a day), when the database is awake anyway. A schedule of
// its own would wake the free database just for this and use up some of its monthly allowance.
public class OldEvents(IServiceScopeFactory scopes, EventImages images, IConfiguration configuration, ILogger<OldEvents> logger)
{
    /// <summary>Setting: how many months an event stays after it's over. 0 = keep them all.</summary>
    public const string KeepMonthsSetting = "Events:KeepMonths";

    private readonly int keepMonths = configuration.GetValue(KeepMonthsSetting, 1);
    private readonly Lock claim = new();
    private DateOnly lastRun;

    /// <summary>True once a day (Seattle time), for the caller that should run the cleanup.</summary>
    public bool ClaimToday()
    {
        if (keepMonths <= 0) return false;
        lock (claim)
        {
            if (lastRun == Seattle.Today) return false;
            lastRun = Seattle.Today;
            return true;
        }
    }

    /// <summary>Deletes the old events and returns how many. Logs failures instead of throwing (for background use).</summary>
    public async Task<int> TryDeleteAsync()
    {
        try
        {
            return await DeleteAsync(Seattle.Today.AddMonths(-keepMonths), CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Couldn't delete old events");
            return 0;
        }
    }

    private async Task<int> DeleteAsync(DateOnly cutoff, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EventsDbContext>();

        // Everything that started before the cutoff; IsOver then looks at how each one ends or repeats.
        var before = cutoff.ToDateTime(TimeOnly.MinValue);
        var old = (await db.Events.Where(e => e.Start < before).ToListAsync(ct)).Where(e => IsOver(e, cutoff)).ToList();
        if (old.Count == 0) return 0;

        db.Events.RemoveRange(old);
        await db.SaveChangesAsync(ct);
        foreach (var e in old)
        {
            logger.LogInformation("Deleted old event {EventId}: {Title}, {Start:yyyy-MM-dd}{Repeats}", e.Id, e.Title, e.Start,
                e.Recurrence.Length > 0 ? $" ({e.Recurrence})" : "");
        }
        foreach (var image in old.Select(e => e.Image).Distinct())
        {
            await ImageCleanup.DeleteIfUnusedAsync(db, images, image, logger, ct);
        }
        logger.LogInformation("Deleted {Count} events that were over before {Cutoff:yyyy-MM-dd}", old.Count, cutoff);
        return old.Count;
    }

    /// <summary>Whether the event's last date ended before the cutoff. A repeating event with no end never is.</summary>
    public static bool IsOver(CalendarEvent e, DateOnly cutoff)
    {
        if (DateOnly.FromDateTime(e.End ?? e.Start) >= cutoff) return false;
        if (e.Recurrence.Length == 0) return true;
        // A rule that can't be read: leave the event for an admin to look at.
        if (!RecurrenceRule.TryParse(e.Recurrence, out var rule, out _)) return false;
        if (rule.Until is null && rule.Count is null) return false;

        var first = DateOnly.FromDateTime(e.Start);
        var nights = DateOnly.FromDateTime(e.End ?? e.Start).DayNumber - first.DayNumber;
        return !Series.Occurrences(e.Start, e.End, e.Recurrence, e.ExcludedDates, cutoff.AddDays(-nights), first.AddYears(100)).Any();
    }
}
