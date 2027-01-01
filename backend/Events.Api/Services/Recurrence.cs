using System.Globalization;

namespace Events.Api.Services;

public enum RepeatFrequency { Daily, Weekly, Monthly }

/// <summary>
/// How an event repeats: a small subset of iCalendar's RRULE, stored as text on the event, for example
/// <c>FREQ=WEEKLY;BYDAY=TH</c> (every Thursday), <c>FREQ=WEEKLY;INTERVAL=2;BYDAY=FR,SA</c>,
/// <c>FREQ=MONTHLY;BYDAY=1SA</c> (first Saturday), <c>FREQ=MONTHLY;BYDAY=1MO,3MO</c> (1st and 3rd Monday),
/// <c>FREQ=MONTHLY;BYDAY=-1SU</c> (last Sunday),
/// <c>FREQ=MONTHLY;BYMONTHDAY=15</c>, with an optional <c>UNTIL=20270301</c> (a date, inclusive) or <c>COUNT=10</c>.
/// The event's own start is the first date; its time and length apply to every date.
/// The frontend has the same logic in src/recurrence.ts: keep the two in step.
/// </summary>
public sealed record RecurrenceRule
{
    public const int MaxLength = 200;
    public const int MaxInterval = 99;
    public const int MaxCount = 999;

    public RepeatFrequency Frequency { get; init; }
    public int Interval { get; init; } = 1;

    /// <summary>Weekly: the days of the week.</summary>
    public IReadOnlyList<DayOfWeek> Weekdays { get; init; } = [];

    /// <summary>Monthly by date: the day of the month (1–31; months without it are skipped).</summary>
    public int? MonthDay { get; init; }

    /// <summary>Monthly by weekday: e.g. the 1st and 3rd Monday. Week is 1–5 (months without a 5th are skipped), or -1 for the last.</summary>
    public IReadOnlyList<MonthlyDay> MonthlyDays { get; init; } = [];

    /// <summary>Last possible date (inclusive), or null.</summary>
    public DateOnly? Until { get; init; }

    /// <summary>Number of dates in all (before skipped dates are taken out), or null.</summary>
    public int? Count { get; init; }

    private static readonly string[] DayCodes = ["SU", "MO", "TU", "WE", "TH", "FR", "SA"];

    public static bool TryParse(string? text, out RecurrenceRule rule, out string error)
    {
        rule = new RecurrenceRule();
        error = string.Empty;
        var value = (text ?? string.Empty).Trim();
        if (value.StartsWith("RRULE:", StringComparison.OrdinalIgnoreCase)) value = value[6..];
        if (value.Length == 0) return Fail("The repeat rule is empty.", out error);
        if (value.Length > MaxLength) return Fail("The repeat rule is too long.", out error);

        RepeatFrequency? frequency = null;
        int interval = 1;
        string? byDay = null, byMonthDay = null;
        DateOnly? until = null;
        int? count = null;

        foreach (var part in value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var eq = part.IndexOf('=');
            if (eq <= 0) return Fail($"\"{part}\" isn't a repeat setting.", out error);
            var key = part[..eq].Trim().ToUpperInvariant();
            var val = part[(eq + 1)..].Trim().ToUpperInvariant();
            switch (key)
            {
                case "FREQ":
                    frequency = val switch
                    {
                        "DAILY" => RepeatFrequency.Daily,
                        "WEEKLY" => RepeatFrequency.Weekly,
                        "MONTHLY" => RepeatFrequency.Monthly,
                        _ => null,
                    };
                    if (frequency is null) return Fail("Events can repeat daily, weekly or monthly.", out error);
                    break;
                case "INTERVAL":
                    if (!int.TryParse(val, NumberStyles.None, CultureInfo.InvariantCulture, out interval) || interval < 1 || interval > MaxInterval)
                        return Fail($"\"Every\" must be a number from 1 to {MaxInterval}.", out error);
                    break;
                case "BYDAY":
                    byDay = val;
                    break;
                case "BYMONTHDAY":
                    byMonthDay = val;
                    break;
                case "UNTIL":
                    if (val.Length < 8 || !DateOnly.TryParseExact(val[..8], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var u))
                        return Fail("The repeat end date isn't a date.", out error);
                    until = u;
                    break;
                case "COUNT":
                    if (!int.TryParse(val, NumberStyles.None, CultureInfo.InvariantCulture, out var c) || c < 1 || c > MaxCount)
                        return Fail($"The number of dates must be from 1 to {MaxCount}.", out error);
                    count = c;
                    break;
                case "WKST":
                    break; // Week start: weeks always start on Monday here.
                default:
                    return Fail($"The repeat setting {key} isn't supported.", out error);
            }
        }

        if (frequency is null) return Fail("Say how often the event repeats.", out error);
        if (until is not null && count is not null) return Fail("A repeat can end on a date or after a number of times, not both.", out error);

        var weekdays = new List<DayOfWeek>();
        int? monthDay = null;
        var monthlyDays = new List<MonthlyDay>();

        switch (frequency)
        {
            case RepeatFrequency.Daily:
                if (byDay is not null || byMonthDay is not null) return Fail("A daily repeat can't pick days.", out error);
                break;

            case RepeatFrequency.Weekly:
                if (byMonthDay is not null) return Fail("A weekly repeat can't pick a day of the month.", out error);
                if (byDay is not null)
                {
                    foreach (var code in byDay.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        var index = Array.IndexOf(DayCodes, code);
                        if (index < 0) return Fail($"\"{code}\" isn't a day of the week.", out error);
                        if (!weekdays.Contains((DayOfWeek)index)) weekdays.Add((DayOfWeek)index);
                    }
                    if (weekdays.Count == 0) return Fail("Pick at least one day of the week.", out error);
                }
                break;

            case RepeatFrequency.Monthly:
                if (byDay is not null && byMonthDay is not null) return Fail("A monthly repeat picks a date or a weekday, not both.", out error);
                if (byMonthDay is not null)
                {
                    if (!int.TryParse(byMonthDay, NumberStyles.None, CultureInfo.InvariantCulture, out var d) || d < 1 || d > 31)
                        return Fail("The day of the month must be from 1 to 31.", out error);
                    monthDay = d;
                }
                if (byDay is not null)
                {
                    // Like 2FR, +1SA, -1SU (the last Sunday) or 1MO,3MO (the 1st and 3rd Monday).
                    foreach (var code in byDay.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        var index = code.Length >= 3 ? Array.IndexOf(DayCodes, code[^2..]) : -1;
                        if (index < 0 || !int.TryParse(code[..^2], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) || n is not (1 or 2 or 3 or 4 or 5 or -1))
                            return Fail("A monthly repeat can be on the 1st, 2nd, 3rd, 4th, 5th or last weekday of the month, like 1MO,3MO.", out error);
                        var day = new MonthlyDay(n, (DayOfWeek)index);
                        if (!monthlyDays.Contains(day)) monthlyDays.Add(day);
                    }
                    if (monthlyDays.Count == 0) return Fail("Pick at least one week and day of the month.", out error);
                }
                break;
        }

        rule = new RecurrenceRule
        {
            Frequency = frequency.Value,
            Interval = interval,
            Weekdays = weekdays.OrderBy(MondayFirst).ToList(),
            MonthDay = monthDay,
            MonthlyDays = monthlyDays.OrderBy(d => d.Order).ToList(),
            Until = until,
            Count = count,
        };
        return true;
    }

    /// <summary>Fills in what the rule leaves to the start date: the weekday (weekly) or the day of the month (monthly).</summary>
    public RecurrenceRule ForStart(DateOnly start) => Frequency switch
    {
        RepeatFrequency.Weekly when Weekdays.Count == 0 => this with { Weekdays = [start.DayOfWeek] },
        RepeatFrequency.Monthly when MonthDay is null && MonthlyDays.Count == 0 => this with { MonthDay = start.Day },
        _ => this,
    };

    public override string ToString()
    {
        var parts = new List<string>
        {
            "FREQ=" + Frequency switch
            {
                RepeatFrequency.Daily => "DAILY",
                RepeatFrequency.Weekly => "WEEKLY",
                _ => "MONTHLY",
            },
        };
        if (Interval != 1) parts.Add($"INTERVAL={Interval}");
        if (Frequency == RepeatFrequency.Weekly && Weekdays.Count > 0)
            parts.Add("BYDAY=" + string.Join(',', Weekdays.OrderBy(MondayFirst).Select(d => DayCodes[(int)d])));
        if (Frequency == RepeatFrequency.Monthly && MonthDay is not null) parts.Add($"BYMONTHDAY={MonthDay}");
        if (Frequency == RepeatFrequency.Monthly && MonthlyDays.Count > 0)
            parts.Add("BYDAY=" + string.Join(',', MonthlyDays.OrderBy(d => d.Order).Select(d => $"{d.Week}{DayCodes[(int)d.Day]}")));
        if (Until is not null) parts.Add($"UNTIL={Until:yyyyMMdd}");
        if (Count is not null) parts.Add($"COUNT={Count}");
        return string.Join(';', parts);
    }

    /// <summary>Whether the rule, starting on <paramref name="start"/>, falls on <paramref name="date"/> (ignoring Until/Count).</summary>
    public bool Matches(DateOnly start, DateOnly date)
    {
        if (date < start) return false;
        switch (Frequency)
        {
            case RepeatFrequency.Daily:
                return (date.DayNumber - start.DayNumber) % Interval == 0;

            case RepeatFrequency.Weekly:
                IReadOnlyList<DayOfWeek> days = Weekdays.Count > 0 ? Weekdays : [start.DayOfWeek];
                if (!days.Contains(date.DayOfWeek)) return false;
                var weeks = (MondayOf(date).DayNumber - MondayOf(start).DayNumber) / 7;
                return weeks % Interval == 0;

            default:
                var months = (date.Year - start.Year) * 12 + date.Month - start.Month;
                if (months % Interval != 0) return false;
                if (MonthlyDays.Count > 0)
                {
                    var nth = (date.Day - 1) / 7 + 1;
                    var last = date.Day + 7 > DateTime.DaysInMonth(date.Year, date.Month);
                    return MonthlyDays.Any(m => m.Day == date.DayOfWeek && (m.Week == nth || (m.Week == -1 && last)));
                }
                return date.Day == (MonthDay ?? start.Day);
        }
    }

    /// <summary>
    /// The dates from <paramref name="from"/> to <paramref name="to"/> (both inclusive) of a series that starts on
    /// <paramref name="start"/>, without the skipped dates.
    /// </summary>
    public IEnumerable<DateOnly> Dates(DateOnly start, DateOnly from, DateOnly to, IReadOnlySet<DateOnly>? skipped = null)
    {
        var last = Until is { } u && u < to ? u : to;
        // A guard against looping for ever on a far-off range: about 30 years.
        if (last.DayNumber - start.DayNumber > 11_000) last = start.AddDays(11_000);
        var counted = 0;
        for (var d = start; d <= last; d = d.AddDays(1))
        {
            if (!Matches(start, d)) continue;
            counted++;
            if (Count is { } c && counted > c) yield break;
            if (d >= from && (skipped is null || !skipped.Contains(d))) yield return d;
        }
    }

    /// <summary>The first date on or after <paramref name="date"/>, or null when the series is over.</summary>
    public DateOnly? FirstOnOrAfter(DateOnly start, DateOnly date, IReadOnlySet<DateOnly>? skipped = null)
    {
        var from = date < start ? start : date;
        foreach (var d in Dates(start, from, from.AddDays(800), skipped)) return d;
        return null;
    }

    /// <summary>How many dates (counted for COUNT) fall before <paramref name="date"/>.</summary>
    public int CountBefore(DateOnly start, DateOnly date) =>
        Dates(start, start, date.AddDays(-1)).Count();

    private static int MondayFirst(DayOfWeek d) => ((int)d + 6) % 7;

    private static DateOnly MondayOf(DateOnly d) => d.AddDays(-MondayFirst(d.DayOfWeek));

    private static bool Fail(string message, out string error)
    {
        error = message;
        return false;
    }
}

/// <summary>A weekday of the month: Week 1–5 (1st–5th) or -1 (the last).</summary>
public readonly record struct MonthlyDay(int Week, DayOfWeek Day)
{
    /// <summary>Sort order: by week (last after the 5th), then Monday first.</summary>
    public int Order => (Week == -1 ? 6 : Week) * 7 + ((int)Day + 6) % 7;
}

/// <summary>A repeating event's dates and how to move it along. Times are Seattle wall-clock, like events.</summary>
public static class Series
{
    public const int MaxSkippedDates = 300;

    /// <summary>Parses "2026-12-25,2027-01-01" (or a list of such strings). Bad entries are left out.</summary>
    public static SortedSet<DateOnly> ParseDates(IEnumerable<string>? values)
    {
        var result = new SortedSet<DateOnly>();
        foreach (var value in values ?? [])
        {
            foreach (var part in (value ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (DateOnly.TryParseExact(part, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) result.Add(d);
            }
        }
        return result;
    }

    public static SortedSet<DateOnly> ParseDates(string? stored) => ParseDates([stored ?? string.Empty]);

    public static string FormatDates(IEnumerable<DateOnly> dates) =>
        string.Join(',', dates.Distinct().Order().Select(FormatDate));

    public static string FormatDate(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static bool TryParseDate(string? value, out DateOnly date) =>
        DateOnly.TryParseExact((value ?? string.Empty).Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    /// <summary>
    /// The start and end of each date of an event from <paramref name="from"/> to <paramref name="to"/>:
    /// just the event itself when it doesn't repeat (or its rule can't be read).
    /// </summary>
    public static IEnumerable<(DateTime Start, DateTime? End)> Occurrences(
        DateTime start, DateTime? end, string recurrence, string skippedDates, DateOnly from, DateOnly to)
    {
        if (recurrence.Length == 0 || !RecurrenceRule.TryParse(recurrence, out var rule, out _))
        {
            var day = DateOnly.FromDateTime(start);
            if (day >= from && day <= to) yield return (start, end);
            yield break;
        }

        var first = DateOnly.FromDateTime(start);
        rule = rule.ForStart(first);
        foreach (var d in rule.Dates(first, from, to, ParseDates(skippedDates)))
        {
            yield return Shift(start, end, d);
        }
    }

    /// <summary>The same times moved to another date.</summary>
    public static (DateTime Start, DateTime? End) Shift(DateTime start, DateTime? end, DateOnly date)
    {
        var newStart = date.ToDateTime(TimeOnly.FromDateTime(start));
        return (newStart, end is null ? (DateTime?)null : newStart + (end.Value - start));
    }

    /// <summary>
    /// Moves a repeating event's start (and end) to its first date on or after <paramref name="date"/>, keeping
    /// its later dates the same; a COUNT is lowered by the dates passed. Returns false when no date is left.
    /// The start itself is a date of the series afterwards, even if it wasn't before.
    /// </summary>
    public static bool TryMoveTo(DateOnly date, ref DateTime start, ref DateTime? end, ref string recurrence, string skippedDates = "")
    {
        if (!RecurrenceRule.TryParse(recurrence, out var rule, out _)) return false;
        var first = DateOnly.FromDateTime(start);
        rule = rule.ForStart(first);
        var next = rule.FirstOnOrAfter(first, date, ParseDates(skippedDates));
        if (next is null) return false;

        if (rule.Count is { } count)
        {
            // Dates passed over still count, even skipped ones.
            rule = rule with { Count = count - rule.CountBefore(first, next.Value) };
        }
        (start, end) = Shift(start, end, next.Value);
        recurrence = rule.ToString();
        return true;
    }
}
