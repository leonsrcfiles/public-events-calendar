using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Events.Api.Data;

namespace Events.Api.Services.Bot;

// Reads an iCalendar feed (.ics): a venue's public Google Calendar, or any calendar app's subscription link.
// Southend Public House / Slightly Furry (https://slightlyfurry.com/pages/taproom) lists no events on its page, only
// "Subscribe to our events" → webcal://calendar.google.com/calendar/ical/<id>/public/basic.ics. Feeds are found on a
// page as webcal/https .ics links or Google Calendar embeds, or the events page can be the .ics link itself.
// Times are converted to Seattle time. Repeating events keep their rule when the calendar can hold it (daily/weekly/
// monthly); changed or cancelled single dates of a series (RECURRENCE-ID) are left to the series.
public static partial class IcsEvents
{
    private const int MaxDescription = 600;

    public static bool LooksLikeIcs(string text) =>
        text.TrimStart('\uFEFF', ' ', '\r', '\n', '\t').StartsWith("BEGIN:VCALENDAR", StringComparison.OrdinalIgnoreCase);

    /// <summary>The calendar feed a page links to or embeds, as an https address, or null (the likeliest, then the first).</summary>
    public static string? FindFeed(string html, Uri baseUri)
    {
        var decoded = WebUtility.HtmlDecode(html);

        // A Google Calendar embed: calendar.google.com/calendar/embed?src=<calendar id>&…
        var embed = GoogleEmbed().Match(decoded);
        if (embed.Success)
        {
            var id = Uri.UnescapeDataString(embed.Groups["src"].Value);
            return $"https://calendar.google.com/calendar/ical/{Uri.EscapeDataString(id)}/public/basic.ics";
        }

        // A subscription link: webcal://…, https://….ics. Subscribe links and addresses that themselves end in .ics come
        // first: a page can also hold a calendar widget's address with the feed inside it, which answers with a web page
        // (Slightly Furry's: https://….herokuapp.com/calendar.html?url=https%3A%2F%2F…basic.ics).
        foreach (var url0 in IcsLink().Matches(decoded).Select(m => m.Value.Trim()).OrderBy(FeedRank))
        {
            var url = url0;
            if (url.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase)) url = "https://" + url[9..];
            if (Uri.TryCreate(baseUri, url, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp))
                return uri.AbsoluteUri;
        }
        return null;
    }

    // 0: made for subscribing (webcal). 1: the address itself is an .ics file. 2: .ics only appears after a "?".
    private static int FeedRank(string url)
    {
        if (url.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase)) return 0;
        return url.Split('?')[0].EndsWith(".ics", StringComparison.OrdinalIgnoreCase) ? 1 : 2;
    }

    /// <summary>What a feed holds, from <paramref name="from"/> on (older one-off events are left out).</summary>
    public record Result(List<FoundEvent> Events, int Repeating, int Unsupported, int Cancelled);

    public static Result Parse(string ics, DateOnly from)
    {
        var lines = Unfold(ics);
        var calendarZone = Zone(lines.FirstOrDefault(l => l.Name == "X-WR-TIMEZONE")?.Value);
        var found = new List<FoundEvent>();
        int repeating = 0, unsupported = 0, cancelled = 0;

        List<Line>? ev = null;
        foreach (var line in lines)
        {
            if (line.Name == "BEGIN" && line.Value.Equals("VEVENT", StringComparison.OrdinalIgnoreCase))
            {
                ev = [];
                continue;
            }
            if (line.Name == "END" && line.Value.Equals("VEVENT", StringComparison.OrdinalIgnoreCase) && ev is not null)
            {
                var item = ev;
                ev = null;

                string? Get(string name) => item.FirstOrDefault(l => l.Name == name)?.Value;
                Line? GetLine(string name) => item.FirstOrDefault(l => l.Name == name);

                if (GetLine("RECURRENCE-ID") is not null) continue; // one changed date of a series: the series covers it
                if (string.Equals(Get("STATUS"), "CANCELLED", StringComparison.OrdinalIgnoreCase))
                {
                    cancelled++;
                    continue;
                }

                var title = Clean(Unescape(Get("SUMMARY") ?? ""));
                if (title.Length == 0) continue;
                if (GetLine("DTSTART") is not { } startLine || ToSeattle(startLine, calendarZone) is not { } start) continue;
                var end = GetLine("DTEND") is { } endLine ? ToSeattle(endLine, calendarZone) : null;

                var rule = "";
                var notes = new List<string> { "Read from the venue's calendar feed." };
                if (Get("RRULE") is { } rrule)
                {
                    rule = NormalizeRule(rrule, calendarZone);
                    if (!RecurrenceRule.TryParse(rule, out _, out _))
                    {
                        unsupported++;
                        continue; // yearly, "every other month on the 2nd Tuesday"…: can't be held as a repeat here
                    }
                    repeating++;
                    if (GetLine("EXDATE") is not null) notes.Add("The venue's calendar skips some dates of it: check the skipped dates.");
                }
                else if (DateOnly.FromDateTime(start.Value) < from)
                {
                    continue; // past
                }

                var timed = !start.AllDay;
                var startTime = timed ? start.Value : start.Value.Date.AddHours(21);
                DateTime? endTime = timed ? end?.Value : null;
                if (endTime is not null && endTime <= startTime) endTime = null;
                if (!timed) notes.Insert(0, "All-day on the venue's calendar (9 PM used).");

                var description = HtmlToText(Unescape(Get("DESCRIPTION") ?? ""));
                var url = Get("URL") ?? "";
                found.Add(new FoundEvent(
                    Title: title,
                    Venue: Clean(Unescape(Get("LOCATION") ?? "")),
                    Start: DateTime.SpecifyKind(startTime, DateTimeKind.Unspecified),
                    End: endTime is null ? null : DateTime.SpecifyKind(endTime.Value, DateTimeKind.Unspecified),
                    TimeStated: timed,
                    Category: string.Empty,
                    Description: Cut(description),
                    ImageNumber: 0,
                    Confidence: "high",
                    Notes: string.Join(' ', notes),
                    ImageUrl: string.Empty,
                    // Calendar entries rarely have their own page; without one, duplicates go by title and date.
                    Link: EventLimits.IsWebUrl(url) ? url : string.Empty,
                    Recurrence: rule));
                continue;
            }
            ev?.Add(line);
        }
        return new Result(found, repeating, unsupported, cancelled);
    }

    // ---------------------------------------------------------------- iCalendar text

    private sealed record Line(string Name, Dictionary<string, string> Params, string Value);

    // Long lines are folded: a line starting with a space or tab continues the one before.
    private static List<Line> Unfold(string ics)
    {
        var raw = new List<string>();
        foreach (var part in ics.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            if (part.Length > 0 && (part[0] == ' ' || part[0] == '\t') && raw.Count > 0) raw[^1] += part[1..];
            else raw.Add(part);
        }

        var lines = new List<Line>();
        foreach (var l in raw)
        {
            var colon = IndexOfValueColon(l);
            if (colon <= 0) continue;
            var head = l[..colon].Split(';');
            var ps = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in head.Skip(1))
            {
                var eq = p.IndexOf('=');
                if (eq > 0) ps[p[..eq]] = p[(eq + 1)..].Trim('"');
            }
            lines.Add(new Line(head[0].ToUpperInvariant(), ps, l[(colon + 1)..]));
        }
        return lines;
    }

    // The colon that starts the value (not one inside a quoted parameter such as TZID="a:b").
    private static int IndexOfValueColon(string line)
    {
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            if (line[i] == '"') quoted = !quoted;
            else if (line[i] == ':' && !quoted) return i;
        }
        return -1;
    }

    private static string Unescape(string value) =>
        value.Replace("\\n", "\n").Replace("\\N", "\n").Replace("\\,", ",").Replace("\\;", ";").Replace("\\\\", "\\");

    private sealed record When(DateTime Value, bool AllDay);

    // DTSTART;TZID=America/Los_Angeles:20261219T210000 | DTSTART:20261220T050000Z | DTSTART;VALUE=DATE:20261219
    private static When? ToSeattle(Line line, TimeZoneInfo? calendarZone)
    {
        var v = line.Value.Trim();
        if (v.Length == 8 || (line.Params.TryGetValue("VALUE", out var kind) && kind.Equals("DATE", StringComparison.OrdinalIgnoreCase)))
        {
            return DateTime.TryParseExact(v[..Math.Min(8, v.Length)], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
                ? new When(d, true)
                : null;
        }

        var utc = v.EndsWith('Z');
        if (!DateTime.TryParseExact(v.TrimEnd('Z'), "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t))
            return null;
        if (utc) return new When(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(t, DateTimeKind.Utc), Seattle.Zone), false);

        // A named zone (or the calendar's) other than Seattle's: convert; no zone at all: as written.
        var zone = line.Params.TryGetValue("TZID", out var tzid) ? Zone(tzid) : calendarZone;
        if (zone is null || zone.Id == Seattle.Zone.Id || zone.BaseUtcOffset == Seattle.Zone.BaseUtcOffset && SameRules(zone)) return new When(t, false);
        var asUtc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(t, DateTimeKind.Unspecified), zone);
        return new When(TimeZoneInfo.ConvertTimeFromUtc(asUtc, Seattle.Zone), false);
    }

    private static bool SameRules(TimeZoneInfo zone) =>
        zone.Id is "America/Los_Angeles" or "Pacific Standard Time" or "US/Pacific" or "America/Vancouver";

    private static TimeZoneInfo? Zone(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(id.Trim());
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return null;
        }
    }

    // Google's rules: "FREQ=WEEKLY;WKST=SU;UNTIL=20270201T075959Z;BYDAY=TU". UNTIL in UTC becomes a Seattle date.
    private static string NormalizeRule(string rrule, TimeZoneInfo? calendarZone)
    {
        var parts = new List<string>();
        foreach (var part in rrule.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var eq = part.IndexOf('=');
            if (eq <= 0) continue;
            var key = part[..eq].ToUpperInvariant();
            var val = part[(eq + 1)..];
            if (key == "WKST") continue;
            if (key == "UNTIL" && val.Length > 8)
            {
                var when = ToSeattle(new Line("UNTIL", new(StringComparer.OrdinalIgnoreCase), val), calendarZone);
                if (when is not null) val = when.Value.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            }
            parts.Add($"{key}={val}");
        }
        return string.Join(';', parts);
    }

    // ---------------------------------------------------------------- text

    private static string HtmlToText(string value)
    {
        var s = Br().Replace(value, "\n");
        s = Tag().Replace(s, "");
        s = WebUtility.HtmlDecode(s);
        s = string.Join('\n', s.Split('\n').Select(l => Spaces().Replace(l, " ").Trim()));
        return BlankLines().Replace(s, "\n\n").Trim();
    }

    private static string Clean(string value) => Spaces().Replace(value.Replace('\n', ' '), " ").Trim();

    private static string Cut(string text)
    {
        if (text.Length <= MaxDescription) return text;
        var cut = text.LastIndexOf(' ', MaxDescription);
        return text[..(cut > 200 ? cut : MaxDescription)].TrimEnd() + "…";
    }

    [GeneratedRegex(@"calendar\.google\.com/calendar/(?:u/\d+/)?embed\?[^""'\s<>]*?\bsrc=(?<src>[^&""'\s<>]+)", RegexOptions.IgnoreCase)]
    private static partial Regex GoogleEmbed();

    [GeneratedRegex(@"(?:webcal|https?)://[^""'\s<>()]+?\.ics\b(?:\?[^""'\s<>()]*)?|(?<=href=[""'])[^""'\s<>]+?\.ics(?=[""'?])", RegexOptions.IgnoreCase)]
    private static partial Regex IcsLink();

    [GeneratedRegex(@"<\s*br\s*/?>|</p>|</div>|</li>", RegexOptions.IgnoreCase)]
    private static partial Regex Br();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex Tag();

    [GeneratedRegex(@"[ \t\u00A0]+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex BlankLines();
}
