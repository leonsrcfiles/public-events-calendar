using System.Globalization;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;

namespace Events.Api.Services.Bot;

// Reads pages that list a bar's regular nights in plain sentences instead of dates, like Pony's home page
// (https://www.ponyseattle.com/): a banner image, a short title line, then "2nd Fridays starting at 9pm is ...".
// Each night becomes one repeating event from its next date on.
//
// What it understands:
//   "Every Sunday", "Every Tuesday from 9pm"            -> FREQ=WEEKLY;BYDAY=SU / TU
//   "1st Thursdays", "4th Friday", "Third Saturdays"    -> FREQ=MONTHLY;BYDAY=1TH / 4FR / 3SA
//   "Last Wednesdays of every month"                    -> FREQ=MONTHLY;BYDAY=-1WE
//   "1st and 3rd Mondays"                               -> FREQ=MONTHLY;BYDAY=1MO,3MO
//   times: "from 9pm", "at 9pm", "9pm-2am", "4pm till 9pm", "9:30 pm to 1am"
// "Every other week" isn't a pattern the calendar offers, so such nights are left out.
public static partial class RegularNights
{
    private const int MaxTitle = 60;
    private const int MaxDescription = 600;

    /// <summary>A night needs at least this many listed to treat the page as a list of regular nights.</summary>
    public const int MinNights = 2;

    private static readonly string[] DayNames = ["sunday", "monday", "tuesday", "wednesday", "thursday", "friday", "saturday"];
    private static readonly string[] DayCodes = ["SU", "MO", "TU", "WE", "TH", "FR", "SA"];

    /// <summary>The regular nights on the page; empty when it doesn't look like such a page.</summary>
    public static List<FoundEvent> Parse(string html, Uri baseUri, DateOnly today)
    {
        var doc = new HtmlParser().ParseDocument(html);
        var found = new List<FoundEvent>();
        var root = (IElement?)doc.QuerySelector("main") ?? doc.Body;
        if (root is null) return found;

        // A title is a short block holding only text, followed by the night's sentence.
        foreach (var block in root.QuerySelectorAll("div, h2, h3, h4, h5, h6, strong, b"))
        {
            if (block.Children.Length > 0) continue;
            var title = Clean(block.TextContent);
            if (title.Length is 0 or > MaxTitle) continue;

            var description = TextAfter(block);
            if (description.Length == 0) continue;

            var rule = ReadRule(description) ?? ReadRule(title);
            if (rule is null) continue;
            if (!RecurrenceRule.TryParse(rule, out var parsed, out _)) continue;

            var next = parsed.FirstOnOrAfter(today, today);
            if (next is null) continue;

            var times = ReadTimes(description);
            var startTime = times?.Start ?? new TimeOnly(21, 0);
            var start = next.Value.ToDateTime(startTime);
            DateTime? end = null;
            if (times?.End is { } endTime)
            {
                end = next.Value.ToDateTime(endTime);
                if (end <= start) end = end.Value.AddDays(1); // "9pm-2am" ends the next morning
            }

            var notes = (times is null ? "Time not stated (9 PM used). " : "") +
                        $"Listed as a regular night (\"{Excerpt(description)}\"), so it was made one repeating event " +
                        "with no end date. Check the repeat before adding.";

            found.Add(new FoundEvent(
                Title: title,
                Venue: string.Empty,
                Start: DateTime.SpecifyKind(start, DateTimeKind.Unspecified),
                End: end is null ? null : DateTime.SpecifyKind(end.Value, DateTimeKind.Unspecified),
                TimeStated: times is not null,
                Category: string.Empty,
                Description: Cut(description),
                ImageNumber: 0,
                Confidence: "high",
                Notes: notes,
                ImageUrl: BannerBefore(block, baseUri),
                // The page has no page per night (only #friday-style anchors shared by several nights), so no link:
                // duplicates are spotted by title and date instead.
                Link: string.Empty,
                Recurrence: rule));
        }

        // A stray match or two on an ordinary page isn't a list of regular nights.
        return found.Count >= MinNights ? found : [];
    }

    /// <summary>The repeat rule a sentence describes, like FREQ=MONTHLY;BYDAY=2FR, or null.</summary>
    public static string? ReadRule(string text)
    {
        var lower = text.ToLowerInvariant();
        if (EveryOther().IsMatch(lower)) return null;

        // Monthly: "1st and 3rd Mondays", "Last Wednesdays", "4th Friday".
        var monthly = Monthly().Match(lower);
        if (monthly.Success)
        {
            var day = DayIndex(monthly.Groups["day"].Value);
            var weeks = WeekWord().Matches(monthly.Groups["weeks"].Value)
                .Select(m => WeekNumber(m.Value))
                .Where(n => n != 0)
                .Distinct()
                .OrderBy(n => n == -1 ? 6 : n)
                .ToList();
            if (day >= 0 && weeks.Count > 0)
            {
                return "FREQ=MONTHLY;BYDAY=" + string.Join(',', weeks.Select(w => $"{w}{DayCodes[day]}"));
            }
        }

        // Weekly: "Every Sunday", "Every Friday and Saturday", "Sundays every week".
        var weekly = Weekly().Match(lower);
        if (weekly.Success)
        {
            var days = DayWord().Matches(weekly.Groups["days"].Value)
                .Select(m => DayIndex(m.Value))
                .Where(i => i >= 0)
                .Distinct()
                .OrderBy(i => (i + 6) % 7)
                .ToList();
            if (days.Count > 0) return "FREQ=WEEKLY;BYDAY=" + string.Join(',', days.Select(i => DayCodes[i]));
        }

        return null;
    }

    /// <summary>The start (and end, for a range) time a sentence states, or null when it states none.</summary>
    public static (TimeOnly Start, TimeOnly? End)? ReadTimes(string text)
    {
        var range = TimeRange().Match(text);
        if (range.Success && ToTime(range.Groups["h1"].Value, range.Groups["m1"].Value, range.Groups["ap1"].Value) is { } s
                          && ToTime(range.Groups["h2"].Value, range.Groups["m2"].Value, range.Groups["ap2"].Value) is { } e)
        {
            return (s, e);
        }

        var single = Time().Match(text);
        if (single.Success && ToTime(single.Groups["h"].Value, single.Groups["m"].Value, single.Groups["ap"].Value) is { } t)
        {
            return (t, null);
        }
        return null;
    }

    private static TimeOnly? ToTime(string hours, string minutes, string ampm)
    {
        if (!int.TryParse(hours, NumberStyles.None, CultureInfo.InvariantCulture, out var h) || h is < 1 or > 12) return null;
        var m = 0;
        if (minutes.Length > 0 && (!int.TryParse(minutes, NumberStyles.None, CultureInfo.InvariantCulture, out m) || m > 59)) return null;
        var pm = ampm.StartsWith('p') || ampm.StartsWith('P');
        h %= 12;
        if (pm) h += 12;
        return new TimeOnly(h, m);
    }

    // The text right after the title, up to the next block (paragraph, image, title…).
    private static string TextAfter(IElement block)
    {
        var parts = new List<string>();
        for (var node = block.NextSibling; node is not null; node = node.NextSibling)
        {
            if (node is IElement el)
            {
                if (el.LocalName is "a" or "span" or "em" or "i" or "strong" or "b" or "br") { parts.Add(el.TextContent); continue; }
                break;
            }
            if (node.NodeType == NodeType.Text) parts.Add(node.TextContent);
        }
        return Clean(string.Join(' ', parts));
    }

    // The banner image just above the title (Pony: <p><img class="banner" src="/2nd-Fridays-…jpg"></p>).
    private static string BannerBefore(IElement block, Uri baseUri)
    {
        var before = block.PreviousElementSibling;
        var img = before?.LocalName == "img" ? before : before?.QuerySelector("img");
        var src = img?.GetAttribute("data-src") ?? img?.GetAttribute("src");
        return !string.IsNullOrWhiteSpace(src) && Uri.TryCreate(baseUri, src.Trim(), out var uri)
               && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            ? uri.AbsoluteUri
            : string.Empty;
    }

    private static int DayIndex(string word)
    {
        var w = word.ToLowerInvariant().TrimEnd('s');
        if (w.EndsWith("day")) return Array.IndexOf(DayNames, w);
        // Short forms: "sun", "tues", "thurs"…
        return Array.FindIndex(DayNames, d => w.Length >= 3 && d.StartsWith(w));
    }

    private static int WeekNumber(string word) => word switch
    {
        "1st" or "first" => 1,
        "2nd" or "second" => 2,
        "3rd" or "third" => 3,
        "4th" or "fourth" => 4,
        "5th" or "fifth" => 5,
        "last" => -1,
        _ => 0,
    };

    private static string Excerpt(string text)
    {
        var cut = text.IndexOfAny(['.', '!', ',']);
        var first = cut > 10 ? text[..cut] : text;
        return first.Length <= 80 ? first : first[..80].TrimEnd() + "…";
    }

    private static string Cut(string text)
    {
        if (text.Length <= MaxDescription) return text;
        var cut = text.LastIndexOf(' ', MaxDescription);
        return text[..(cut > 200 ? cut : MaxDescription)].TrimEnd(',', ';', ':') + "…";
    }

    private const string Day = @"(?:sun|mon|tue|tues|wed|thu|thur|thurs|fri|sat)(?:day)?s?|(?:sunday|monday|tuesday|wednesday|thursday|friday|saturday)s?";
    private const string Week = @"1st|2nd|3rd|4th|5th|first|second|third|fourth|fifth|last";

    [GeneratedRegex(@"\bevery\s+other\b|\bbi-?weekly\b|\balternate\b")]
    private static partial Regex EveryOther();

    [GeneratedRegex(@"\b(?<weeks>(?:" + Week + @")(?:\s*(?:,|and|&|/)\s*(?:" + Week + @"))*)\s+(?<day>" + Day + @")\b")]
    private static partial Regex Monthly();

    [GeneratedRegex(@"\b(?:" + Week + @")\b")]
    private static partial Regex WeekWord();

    [GeneratedRegex(@"\bevery\s+(?<days>(?:" + Day + @")(?:\s*(?:,|and|&|/)\s*(?:" + Day + @"))*)\b")]
    private static partial Regex Weekly();

    [GeneratedRegex(@"\b(?:" + Day + @")\b")]
    private static partial Regex DayWord();

    [GeneratedRegex(@"\b(?<h1>\d{1,2})(?::(?<m1>\d{2}))?\s*(?<ap1>[ap])\.?m?\.?\s*(?:-|–|—|to|till|til|until|'til)\s*(?<h2>\d{1,2})(?::(?<m2>\d{2}))?\s*(?<ap2>[ap])\.?m\b", RegexOptions.IgnoreCase)]
    private static partial Regex TimeRange();

    [GeneratedRegex(@"\b(?<h>\d{1,2})(?::(?<m>\d{2}))?\s*(?<ap>[ap])\.?m\b", RegexOptions.IgnoreCase)]
    private static partial Regex Time();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    private static string Clean(string? text) => Whitespace().Replace(text ?? string.Empty, " ").Trim();
}
