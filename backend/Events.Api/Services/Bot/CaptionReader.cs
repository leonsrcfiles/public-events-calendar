using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Events.Api.Services.Bot;

// Turns an Instagram caption into suggested events with plain rules (no AI). It doesn't need to be clever: every
// suggestion opens in the event form for the admin to check. It reads:
// - dates written out ("Fri Dec 19", "December 19th", "19 Dec", "12/19", "12.19.26"), one event per date;
// - with no date, "tonight" / "tomorrow" / a single weekday ("this Friday"), counted from the day of the post;
// - with no date, a regular night ("every Thursday", "1st & 3rd Fridays"): one repeating event (RegularNights' rules);
// - the first time or time range ("9pm", "10pm-2am"), else 9 PM, marked "time not stated";
// - the title: the first line that isn't only a date, a time or hashtags.
// A caption with none of these gives nothing (most posts aren't event announcements).
public static partial class CaptionReader
{
    public const int MaxDates = 8;
    private const int MaxTitle = 100;
    private const int MaxDescription = 1500;

    private static readonly CultureInfo En = CultureInfo.GetCultureInfo("en-US");

    /// <param name="posted">When it was posted, Seattle time.</param>
    /// <param name="imageUrl">The post's image (or a video's cover), used as the flyer, or empty.</param>
    public static List<FoundEvent> Read(string? caption, DateTime posted, string imageUrl)
    {
        var text = (caption ?? string.Empty).Replace("\r", "");
        var found = new List<FoundEvent>();
        if (text.Trim().Length == 0) return found;

        var postedDay = DateOnly.FromDateTime(posted);
        var title = TitleOf(text);
        if (title.Length == 0) return found;

        var times = RegularNights.ReadTimes(DottedTime().Replace(text, "${h}:${m}${ap}"));
        var startTime = times?.Start ?? new TimeOnly(21, 0);
        var timeNote = times is null ? "Time not stated (9 PM used)." : "";
        var description = DescriptionOf(text);

        FoundEvent Make(DateOnly day, string how, string repeat = "")
        {
            var start = day.ToDateTime(startTime);
            DateTime? end = null;
            if (times?.End is { } endTime)
            {
                end = day.ToDateTime(endTime);
                if (end <= start) end = end.Value.AddDays(1); // "10pm-2am" ends the next morning
            }
            var notes = string.Join(' ', new[]
            {
                $"Read from an Instagram post: {how}.",
                timeNote,
                "Check the details before adding.",
            }.Where(n => n.Length > 0));
            return new FoundEvent(
                Title: title,
                Venue: string.Empty,
                Start: DateTime.SpecifyKind(start, DateTimeKind.Unspecified),
                End: end is null ? null : DateTime.SpecifyKind(end.Value, DateTimeKind.Unspecified),
                TimeStated: times is not null,
                Category: string.Empty,
                Description: description,
                ImageNumber: 0,
                Confidence: "low",
                Notes: notes,
                ImageUrl: imageUrl,
                // No link: several events can come from one post, and an Instagram post shouldn't stop the same
                // event from a venue's own page counting as a duplicate. The post is kept as the source instead.
                Link: string.Empty,
                Recurrence: repeat);
        }

        // 1. Dates written out: one event each.
        var dates = DatesIn(text, postedDay);
        if (dates.Count > 0)
        {
            foreach (var (day, said) in dates.Take(MaxDates))
            {
                found.Add(Make(day, $"date from \"{said}\""));
            }
            return found;
        }

        // 2. A regular night: one repeating event from its next date.
        if (RegularNights.ReadRule(text) is { } rule
            && RecurrenceRule.TryParse(rule, out var parsed, out _)
            && parsed.FirstOnOrAfter(postedDay, postedDay) is { } next)
        {
            found.Add(Make(next, "it describes a regular night, so it was made a repeating event with no end date", rule));
            return found;
        }

        // 3. "Tonight", "tomorrow" or one weekday, from the day of the post.
        if (RelativeDay(text, postedDay) is { } relative)
        {
            found.Add(Make(relative.Day, $"date worked out from \"{relative.Said}\" and the day it was posted"));
        }
        return found;
    }

    /// <summary>A post that names no date: one event on <paramref name="day"/> for the admin to correct from the flyer.</summary>
    public static FoundEvent Undated(string? caption, DateOnly day, string imageUrl, string account)
    {
        var text = (caption ?? string.Empty).Replace("\r", "");
        var title = TitleOf(text);
        if (title.Length == 0) title = $"Post from @{account}";
        var times = RegularNights.ReadTimes(DottedTime().Replace(text, "${h}:${m}${ap}"));
        var start = day.ToDateTime(times?.Start ?? new TimeOnly(21, 0));
        DateTime? end = null;
        if (times?.End is { } endTime)
        {
            end = day.ToDateTime(endTime);
            if (end <= start) end = end.Value.AddDays(1);
        }
        return new FoundEvent(
            Title: title,
            Venue: string.Empty,
            Start: DateTime.SpecifyKind(start, DateTimeKind.Unspecified),
            End: end is null ? null : DateTime.SpecifyKind(end.Value, DateTimeKind.Unspecified),
            TimeStated: times is not null,
            Category: string.Empty,
            Description: DescriptionOf(text),
            ImageNumber: 0,
            Confidence: "low",
            Notes: "No date in the caption, so today's date is a placeholder: set the date (and time) from the flyer, " +
                   "or dismiss it if the post isn't an event.",
            ImageUrl: imageUrl,
            Link: string.Empty);
    }

    // ---------------------------------------------------------------- dates

    private static readonly string[] Months =
        ["jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec"];

    /// <summary>Every date written in the text, in order, without repeats.</summary>
    public static List<(DateOnly Day, string Said)> DatesIn(string text, DateOnly posted)
    {
        var hits = new List<(int Index, DateOnly Day, string Said)>();

        foreach (Match m in MonthFirst().Matches(text))
        {
            if (ToDate(MonthIndex(m.Groups["mon"].Value), m.Groups["day"].Value, m.Groups["year"].Value, posted) is { } d)
                hits.Add((m.Index, d, m.Value.Trim()));
        }
        foreach (Match m in DayFirst().Matches(text))
        {
            if (hits.Any(h => Overlaps(h.Index, h.Said.Length, m.Index, m.Length))) continue;
            if (ToDate(MonthIndex(m.Groups["mon"].Value), m.Groups["day"].Value, m.Groups["year"].Value, posted) is { } d)
                hits.Add((m.Index, d, m.Value.Trim()));
        }
        foreach (Match m in Numeric().Matches(text))
        {
            if (hits.Any(h => Overlaps(h.Index, h.Said.Length, m.Index, m.Length))) continue;
            if (!int.TryParse(m.Groups["m"].Value, out var month)) continue;
            if (ToDate(month, m.Groups["d"].Value, m.Groups["y"].Value, posted) is { } d)
                hits.Add((m.Index, d, m.Value.Trim()));
        }

        return hits.OrderBy(h => h.Index)
            .GroupBy(h => h.Day)
            .Select(g => (g.First().Day, g.First().Said))
            .ToList();
    }

    private static bool Overlaps(int a, int aLength, int b, int bLength) => a < b + bLength && b < a + aLength;

    private static int MonthIndex(string word)
    {
        var w = word.ToLowerInvariant();
        return Array.FindIndex(Months, m => w.StartsWith(m)) + 1; // 0 when not a month
    }

    // A month and day; with no year, the next time it comes round from about the day of the post (a date a few
    // days earlier is a recap or a typo, so it stays in that year and is dropped later as past).
    private static DateOnly? ToDate(int month, string dayText, string yearText, DateOnly posted)
    {
        if (month is < 1 or > 12 || !int.TryParse(dayText, out var day)) return null;
        int year;
        if (yearText.Length > 0 && int.TryParse(yearText, out var y))
        {
            year = y < 100 ? 2000 + y : y;
        }
        else
        {
            year = posted.Year;
            if (day <= DateTime.DaysInMonth(year, month) && new DateOnly(year, month, day) < posted.AddDays(-14)) year++;
        }
        if (year < 2000 || year > 2100 || day < 1 || day > DateTime.DaysInMonth(year, month)) return null;
        return new DateOnly(year, month, day);
    }

    private static (DateOnly Day, string Said)? RelativeDay(string text, DateOnly posted)
    {
        var lower = text.ToLowerInvariant();
        var tonight = Tonight().Match(lower);
        if (tonight.Success) return (posted, tonight.Value);
        var tomorrow = Tomorrow().Match(lower);
        if (tomorrow.Success) return (posted.AddDays(1), tomorrow.Value);

        // One weekday named (several are usually a weekly schedule or a lineup: too unsure).
        var days = WeekdayWord().Matches(lower)
            .Select(m => (Index: DayIndex(m.Groups["day"].Value), Said: m.Value))
            .Where(d => d.Index >= 0)
            .ToList();
        if (days.Select(d => d.Index).Distinct().Count() != 1) return null;
        var target = (DayOfWeek)days[0].Index;
        var date = posted;
        while (date.DayOfWeek != target) date = date.AddDays(1);
        return (date, days[0].Said);
    }

    private static readonly string[] DayNames = ["sunday", "monday", "tuesday", "wednesday", "thursday", "friday", "saturday"];

    private static int DayIndex(string word)
    {
        var w = word.ToLowerInvariant();
        return Array.FindIndex(DayNames, d => w.Length >= 3 && d.StartsWith(w[..Math.Min(w.Length, 3)]));
    }

    // ---------------------------------------------------------------- title and description

    private static string TitleOf(string text)
    {
        foreach (var raw in text.Split('\n'))
        {
            var line = TitleFrom(Tidy(raw));
            if (line.Length == 0) continue;
            if (line.Length <= MaxTitle) return line;
            var cut = line.LastIndexOf(' ', MaxTitle);
            return line[..(cut > 20 ? cut : MaxTitle)].TrimEnd(',', ';', ':', '-', '|') + "…";
        }
        return string.Empty;
    }

    // A line without its dates, times, weekdays and repeat words, up to its first sentence; empty if nothing
    // name-like is left ("FRI 12/19", "TONIGHT!!", "doors 10pm").
    private static string TitleFrom(string line)
    {
        line = DottedTime().Replace(line, "${h}:${m}${ap}");
        if (LeftoverWords(line) == 0) return string.Empty;
        var s = MonthFirst().Replace(line, " ");
        s = DayFirst().Replace(s, " ");
        s = Numeric().Replace(s, " ");
        s = AnyTime().Replace(s, " ");
        s = RepeatWords().Replace(s, " ");
        s = WeekdayWord().Replace(s, " ");
        s = LeadWords().Replace(s, " ");
        s = Spaces().Replace(s, " ").Trim();

        // First sentence only ("Sapphic social. Tickets $10/15." → "Sapphic social").
        var stop = SentenceEnd().Match(s);
        if (stop.Success && stop.Index >= 6) s = s[..stop.Index];

        // Separators and small words left hanging where a date or time was taken out.
        string before;
        do
        {
            before = s;
            s = s.Trim(' ', '-', '|', '•', '·', '*', '~', ':', ',', '.', '—', '–', '_', '/', '!', '@', '+', '(', ')');
            s = DanglingEnd().Replace(s, "");
            s = DanglingStart().Replace(s, "");
            s = EmptyBrackets().Replace(s, " ");
            s = Spaces().Replace(s, " ");
        } while (s != before);
        return Letters(s) >= 3 ? s : string.Empty;
    }

    // Words left once dates, times, weekdays and filler words are taken out.
    private static int LeftoverWords(string line)
    {
        var s = MonthFirst().Replace(line, " ");
        s = DayFirst().Replace(s, " ");
        s = Numeric().Replace(s, " ");
        s = AnyTime().Replace(s, " ");
        s = WeekdayWord().Replace(s.ToLowerInvariant(), " ");
        s = Filler().Replace(s, " ");
        return LetterWord().Matches(s).Count;
    }

    private static int Letters(string s) => s.Count(char.IsLetter);

    // No emoji or symbols, no hashtags or @mentions, single spaces, no separators at the ends.
    private static string Tidy(string line)
    {
        var sb = new StringBuilder(line.Length);
        foreach (var rune in line.EnumerateRunes())
        {
            var cat = Rune.GetUnicodeCategory(rune);
            if (cat is UnicodeCategory.OtherSymbol or UnicodeCategory.Surrogate or UnicodeCategory.PrivateUse
                or UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.Format)
            {
                sb.Append(' ');
                continue;
            }
            sb.Append(rune.ToString());
        }
        var s = HashOrMention().Replace(sb.ToString(), " ");
        s = Spaces().Replace(s, " ").Trim();
        return s.Trim('-', '|', '•', '·', '*', '~', ':', ',', '.', ' ', '—', '–', '_', '/', '!');
    }

    // The caption without its trailing block of hashtags, as tidy paragraphs.
    private static string DescriptionOf(string text)
    {
        var lines = text.Split('\n').Select(l => Spaces().Replace(l, " ").Trim()).ToList();
        while (lines.Count > 0 && (lines[^1].Length == 0 || OnlyTags().IsMatch(lines[^1]))) lines.RemoveAt(lines.Count - 1);
        var joined = string.Join('\n', lines);
        joined = BlankLines().Replace(joined, "\n\n").Trim();
        if (joined.Length <= MaxDescription) return joined;
        var cut = joined.LastIndexOf(' ', MaxDescription);
        return joined[..(cut > 200 ? cut : MaxDescription)].TrimEnd() + "…";
    }

    // ---------------------------------------------------------------- patterns

    private const string Month = @"jan(?:uary)?|feb(?:ruary)?|mar(?:ch)?|apr(?:il)?|may|june?|july?|aug(?:ust)?|sept?(?:ember)?|oct(?:ober)?|nov(?:ember)?|dec(?:ember)?";

    // "Dec 19", "December 19th", "Dec. 19, 2026"
    [GeneratedRegex(@"\b(?<mon>" + Month + @")\.?\s+(?<day>3[01]|[12]\d|0?[1-9])(?:st|nd|rd|th)?\b(?:,?\s+(?<year>20\d{2})\b)?", RegexOptions.IgnoreCase)]
    private static partial Regex MonthFirst();

    // "19 Dec", "19th of December"
    [GeneratedRegex(@"\b(?<day>3[01]|[12]\d|0?[1-9])(?:st|nd|rd|th)?\s+(?:of\s+)?(?<mon>" + Month + @")\b\.?(?:,?\s+(?<year>20\d{2})\b)?", RegexOptions.IgnoreCase)]
    private static partial Regex DayFirst();

    // "12/19", "12.19", "12/19/26", "12-19-2026" (US order). Not a price ("$10/15") or a time ("9.30pm").
    [GeneratedRegex(@"(?<![\d$£€.:/])\b(?<m>1[0-2]|0?[1-9])[/.\-](?<d>3[01]|[12]\d|0?[1-9])(?:[/.\-](?<y>20\d{2}|\d{2}))?\b(?![\d/.:]|\s*[ap]\.?m\b|\s*%)", RegexOptions.IgnoreCase)]
    private static partial Regex Numeric();

    [GeneratedRegex(@"\b(?:tonight|tonite|this\s+evening)\b")]
    private static partial Regex Tonight();

    [GeneratedRegex(@"\btomorrow(?:\s+night)?\b|\btmrw\b")]
    private static partial Regex Tomorrow();

    // "Friday", "this Friday", or a short form next to a date or time ("Fri 12/19", "Sat. 9pm", "Thu,"); not
    // "Fridays" (usually a regular night) and not words like "sun" or "sat" in a sentence.
    [GeneratedRegex(@"\b(?:this\s+|next\s+)?(?:(?<day>sunday|monday|tuesday|wednesday|thursday|friday|saturday)\b(?!s\b)|(?<day>sun|mon|tues?|wed|thu|thur|thurs|fri|sat)\b(?=\.?\s*(?:\d|,|\||/|$)))", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex WeekdayWord();

    [GeneratedRegex(@"\b\d{1,2}(?::\d{2})?\s*[ap]\.?m\.?\b|\b\d{1,2}(?::\d{2})?\s*(?:-|–|—|to|till|til)\s*\d{1,2}(?::\d{2})?\s*[ap]\.?m\.?\b", RegexOptions.IgnoreCase)]
    private static partial Regex AnyTime();

    [GeneratedRegex(@"\b(?:tonight|tonite|tomorrow|this|next|weekend|week|doors?|at|from|til+|till|until|to|and|the|night|nite|pm|am|presents?|join|us|come|out)\b")]
    private static partial Regex Filler();

    // "every Sunday", "1st & 3rd Fridays", "Sundays", "every week"
    [GeneratedRegex(@"\b(?:every\s+(?:other\s+)?|(?:(?:1st|2nd|3rd|4th|first|second|third|fourth|last)\s*(?:,|and|&|/)?\s*)+)(?:sun|mon|tues?|wed|thu|thur|thurs|fri|sat)(?:day|nesday|urday|rsday|sday)?s?\b|\b(?:sun|mon|tues|wednes|thurs|fri|satur)days\b|\bevery\s+(?:week|month|night)\b", RegexOptions.IgnoreCase)]
    private static partial Regex RepeatWords();

    // Words that lead into a date rather than name the event.
    [GeneratedRegex(@"\b(?:save\s+the\s+date|tonight|tonite|tomorrow(?:\s+night)?|this\s+weekend|returns?|doors?(?:\s+open)?)\b", RegexOptions.IgnoreCase)]
    private static partial Regex LeadWords();

    [GeneratedRegex(@"[.!?](?:\s|$)")]
    private static partial Regex SentenceEnd();

    [GeneratedRegex(@"(?:\s+(?:at|from|on|to|till|til|until|and|&|with|w/|starting|starts|from|is|are|this|next|of|the|in|@))+\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex DanglingEnd();

    [GeneratedRegex(@"^(?:(?:at|from|on|this|next|and|&|of|is)\s+)+", RegexOptions.IgnoreCase)]
    private static partial Regex DanglingStart();

    [GeneratedRegex(@"\(\s*\)|\[\s*\]")]
    private static partial Regex EmptyBrackets();

    // "11.30am" → "11:30am", so the time reader sees it.
    [GeneratedRegex(@"\b(?<h>\d{1,2})\.(?<m>[0-5]\d)\s*(?<ap>[ap]\.?m)", RegexOptions.IgnoreCase)]
    private static partial Regex DottedTime();

    [GeneratedRegex(@"\p{L}{2,}")]
    private static partial Regex LetterWord();

    [GeneratedRegex(@"[#@][\p{L}\p{N}_.]+")]
    private static partial Regex HashOrMention();

    [GeneratedRegex(@"^(?:\s*[#@][\p{L}\p{N}_.]+)+\s*$")]
    private static partial Regex OnlyTags();

    [GeneratedRegex(@"[ \t\u00A0]+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex BlankLines();
}
