using System.Globalization;
using System.Text.RegularExpressions;

namespace Events.Api.Services.Bot;

/// <summary>A found event that will become a suggestion, with the location picked for it.</summary>
/// <param name="PageLink">Combined events: the first date's own page (shown to the admin, not used to spot duplicates).</param>
/// <param name="Combined">Made by <see cref="RepeatFinder"/> from several dates of the same event.</param>
public sealed record Candidate(FoundEvent Event, int? LocationId, string LocationName, string PageLink = "", bool Combined = false);

// Venue pages list a weekly or monthly night once per date. When the same event (same title, place, time and
// length) is listed on at least MinDates dates in a steady pattern, it's suggested once, as a repeating event.
public static partial class RepeatFinder
{
    public const int MinDates = 3;

    /// <summary>The candidates, with each steady run of dates replaced (at its first date's place) by one repeating event.</summary>
    public static List<Candidate> Combine(IReadOnlyList<Candidate> candidates, out int merged)
    {
        merged = 0;
        var replaced = new Dictionary<Candidate, Candidate?>(ReferenceEqualityComparer.Instance);

        var groups = candidates
            .Where(c => c.Event.Recurrence.Length == 0 && !c.Event.SeparateDates)
            .GroupBy(c => (
                Title: TitleKey(c.Event.Title),
                Place: c.LocationName.Trim().ToUpperInvariant(),
                Time: TimeOnly.FromDateTime(c.Event.Start),
                Length: c.Event.End is { } end ? end - c.Event.Start : (TimeSpan?)null));

        foreach (var group in groups)
        {
            if (group.Key.Title.Length == 0) continue;
            var members = group.OrderBy(c => c.Event.Start).ToList();
            var dates = members.Select(c => DateOnly.FromDateTime(c.Event.Start)).ToList();
            // The same event twice on one day isn't a simple series.
            if (dates.Count < MinDates || dates.Distinct().Count() != dates.Count) continue;
            if (Pattern(dates) is not { } rule) continue;

            var first = members[0];
            var note = $"Listed on {dates.Count} dates ({DateList(dates)}), so it was made one repeating event " +
                       "with no end date. Check the repeat before adding.";
            var combined = new Candidate(
                first.Event with
                {
                    Recurrence = rule.ToString(),
                    Link = string.Empty,
                    Notes = string.Join(' ', new[] { first.Event.Notes, note }.Where(n => n.Length > 0)),
                },
                first.LocationId,
                first.LocationName,
                PageLink: first.Event.Link,
                Combined: true);

            replaced[first] = combined;
            foreach (var other in members.Skip(1)) replaced[other] = null;
            merged += members.Count - 1;
        }

        var result = new List<Candidate>();
        foreach (var c in candidates)
        {
            if (!replaced.TryGetValue(c, out var replacement)) result.Add(c);
            else if (replacement is not null) result.Add(replacement);
        }
        return result;
    }

    /// <summary>
    /// Every week, or the same weekday(s) of the month (like the 1st and 3rd Monday, or the last Sunday), or null.
    /// The rule must give exactly these dates from the first to the last, and a monthly one must come round at least
    /// once (some week of the month listed twice), so a few unrelated dates aren't taken for a pattern.
    /// Every other week isn't a pattern here (Leon prefers "1st and 3rd Monday").
    /// </summary>
    public static RecurrenceRule? Pattern(IReadOnlyList<DateOnly> dates)
    {
        if (dates.Count < 2) return null;
        if (dates.Zip(dates.Skip(1), (a, b) => b.DayNumber - a.DayNumber).All(gap => gap == 7))
        {
            return new RecurrenceRule { Frequency = RepeatFrequency.Weekly, Weekdays = [dates[0].DayOfWeek] };
        }
        if (dates.Any(d => d.DayOfWeek != dates[0].DayOfWeek)) return null;

        // First try the 1st–4th week of each date (5th = last), then the same with dates in the last week as "last".
        foreach (var useLast in new[] { false, true })
        {
            var days = dates
                .Select(d => new MonthlyDay(WeekOf(d, useLast), d.DayOfWeek))
                .Distinct()
                .OrderBy(m => m.Order)
                .ToList();
            if (days.Count >= dates.Count) continue;

            var rule = new RecurrenceRule { Frequency = RepeatFrequency.Monthly, MonthlyDays = days };
            if (rule.Dates(dates[0], dates[0], dates[^1]).SequenceEqual(dates)) return rule;
        }
        return null;
    }

    private static bool IsLastWeek(DateOnly d) => d.Day + 7 > DateTime.DaysInMonth(d.Year, d.Month);

    // 1–4 for the 1st–4th week of the month, -1 for a 5th; with useLast, any date in the month's last 7 days is -1.
    private static int WeekOf(DateOnly d, bool useLast)
    {
        if (useLast && IsLastWeek(d)) return -1;
        var week = (d.Day - 1) / 7 + 1;
        return week <= 4 ? week : -1;
    }

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex Word();

    private static string TitleKey(string title) =>
        string.Join(' ', Word().Matches(title.ToLowerInvariant()).Select(m => m.Value));

    private static string DateList(IReadOnlyList<DateOnly> dates)
    {
        var shown = dates.Take(6).Select(d => d.ToString("MMM d", CultureInfo.InvariantCulture)).ToList();
        return dates.Count > 6 ? string.Join(", ", shown) + ", …" : string.Join(", ", shown);
    }
}
