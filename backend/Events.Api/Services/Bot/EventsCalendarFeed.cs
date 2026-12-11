using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Events.Api.Services.Bot;

/// <summary>Where an EventsCalendar.co widget gets its events: the account and its Eventbrite calendars.</summary>
/// <param name="OtherSources">Kinds of connected accounts the bot can't read yet (e.g. "google"), for the log.</param>
public sealed record EventsCalendarConfig(
    string ProjectId, string UserId, string BrokerUrl, List<string> EventbriteCalendars, List<string> OtherSources);

/// <summary>One page of a widget's events feed.</summary>
public sealed record EventsCalendarPage(List<FoundEvent> Events, string? NextToken, DateTime? LastStart);

// Some venues embed an EventsCalendar.co widget (e.g. Asylum Collective, https://www.asylumcollective.org/events:
// <div data-events-calendar-app data-project-id="proj_…"> + dist.eventscalendar.co/embed.js). The events load in the
// browser with JavaScript, so the page itself has none. The bot reads the same feed the widget does:
//  1. https://inffuse.eventscalendar.co/js/v0.1/calendar/data?exclude=events&id=<project>&platform=web
//     -> site.meta.user_id, project.data.external_accounts[type=eventbrite].calendars[].id, project.meta.flags.brokerUrl
//  2. <broker>/api/eventbrite/next?count=50&from=<ms>&user=…&project=…&calendar=… (then &next_token=… for more)
//     -> { result, events: [{ title, description, image, start_time, end_time (UTC), event_link, tickets_link }], next_token }
// Every date is its own event with its own Eventbrite link. This feed isn't a published API: if it changes, the check
// for that location fails with an error in the log.
public static partial class EventsCalendarFeed
{
    public const string DefaultBroker = "https://broker.eventscalendar.co";

    /// <summary>Events asked for per request, and the most requests per calendar in one check.</summary>
    public const int PageSize = 50;
    public const int MaxPages = 8;

    private const int MaxDescription = 600;

    /// <summary>The widget's project id when the page embeds an EventsCalendar.co widget, else null.</summary>
    public static string? FindProjectId(string html)
    {
        if (!html.Contains("eventscalendar.co", StringComparison.OrdinalIgnoreCase)) return null;
        var m = ProjectAttr().Match(html);
        return m.Success ? m.Groups[1].Value : null;
    }

    public static string ConfigUrl(string projectId) =>
        $"https://inffuse.eventscalendar.co/js/v0.1/calendar/data?exclude=events&id={Uri.EscapeDataString(projectId)}&platform=web";

    /// <summary>Reads the widget's settings, or null when they don't say whose events to show.</summary>
    public static EventsCalendarConfig? ReadConfig(string json, string projectId)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(json);
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
        if (root is null) return null;

        var project = root["project"];
        var user = JsonRead.Str(root["site"]?["meta"]?["user_id"]) ?? JsonRead.Str(project?["meta"]?["user_id"]);
        if (string.IsNullOrWhiteSpace(user)) return null;

        // The widget may be pointed at another broker server; only accept one of EventsCalendar.co's own.
        var broker = JsonRead.Str(project?["meta"]?["flags"]?["brokerUrl"]) ?? JsonRead.Str(project?["flags"]?["brokerUrl"]);
        if (broker is null || !Uri.TryCreate(broker, UriKind.Absolute, out var brokerUri) || brokerUri.Scheme != Uri.UriSchemeHttps
            || !(brokerUri.Host == "eventscalendar.co" || brokerUri.Host.EndsWith(".eventscalendar.co", StringComparison.OrdinalIgnoreCase)))
        {
            broker = DefaultBroker;
        }

        var calendars = new List<string>();
        var others = new List<string>();
        foreach (var account in project?["data"]?["external_accounts"] as JsonArray ?? [])
        {
            var type = JsonRead.Str(account?["type"]) ?? "unknown";
            if (type != "eventbrite")
            {
                others.Add(type);
                continue;
            }
            foreach (var calendar in account?["calendars"] as JsonArray ?? [])
            {
                var id = JsonRead.Str(calendar?["id"]) ?? (JsonRead.Int(calendar?["id"]) is { } n ? n.ToString(CultureInfo.InvariantCulture) : null);
                if (!string.IsNullOrWhiteSpace(id) && !calendars.Contains(id)) calendars.Add(id);
            }
        }

        return new EventsCalendarConfig(projectId, user, broker.TrimEnd('/'), calendars, others.Distinct().ToList());
    }

    public static string FeedUrl(EventsCalendarConfig config, string calendarId, DateTime fromUtc, string? nextToken)
    {
        var from = new DateTimeOffset(DateTime.SpecifyKind(fromUtc, DateTimeKind.Utc)).ToUnixTimeMilliseconds();
        var url = $"{config.BrokerUrl}/api/eventbrite/next?count={PageSize}&from={from}" +
                  $"&user={Uri.EscapeDataString(config.UserId)}&project={Uri.EscapeDataString(config.ProjectId)}" +
                  $"&calendar={Uri.EscapeDataString(calendarId)}";
        return nextToken is null ? url : $"{url}&next_token={Uri.EscapeDataString(nextToken)}";
    }

    /// <summary>One page of the feed. Throws BotSourceException when the answer isn't the feed.</summary>
    public static EventsCalendarPage ParsePage(string json)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(json);
        }
        catch (System.Text.Json.JsonException)
        {
            throw new BotSourceException("The events calendar feed didn't answer with event data.");
        }
        if (root is null || JsonRead.Bool(root["result"]) != true || root["events"] is not JsonArray list)
        {
            throw new BotSourceException("The events calendar feed didn't answer with event data.");
        }

        var events = new List<FoundEvent>();
        DateTime? last = null;
        foreach (var ev in list)
        {
            if (ev is null || !TryParseUtc(JsonRead.Str(ev["start_time"]), out var startUtc)) continue;
            var start = ToSeattle(startUtc);
            if (last is null || start > last) last = start;

            var title = Clean(WebUtility.HtmlDecode(JsonRead.Str(ev["title"]) ?? string.Empty));
            if (title.Length == 0) continue;
            DateTime? end = TryParseUtc(JsonRead.Str(ev["end_time"]), out var endUtc) && endUtc > startUtc ? ToSeattle(endUtc) : null;

            var link = WebLink(JsonRead.Str(ev["event_link"])) ?? WebLink(JsonRead.Str(ev["tickets_link"])) ?? string.Empty;
            var source = JsonRead.Str(ev["source"]) is { Length: > 0 } s ? char.ToUpperInvariant(s[0]) + s[1..] : "the feed";

            events.Add(new FoundEvent(
                Title: title,
                Venue: string.Empty,
                Start: start,
                End: end,
                TimeStated: true,
                Category: string.Empty,
                Description: Cut(Clean(WebUtility.HtmlDecode(Tags().Replace(JsonRead.Str(ev["description"]) ?? string.Empty, " ")))),
                ImageNumber: 0,
                Confidence: "high",
                Notes: $"Read from the venue's events calendar ({source}).",
                ImageUrl: WebLink(JsonRead.Str(ev["image"])) ?? string.Empty,
                Link: link));
        }

        var next = JsonRead.Str(root["next_token"]);
        return new EventsCalendarPage(events, string.IsNullOrWhiteSpace(next) ? null : next, last);
    }

    private static string? WebLink(string? value) =>
        !string.IsNullOrWhiteSpace(value) && Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            ? uri.AbsoluteUri
            : null;

    private static bool TryParseUtc(string? value, out DateTime utc)
    {
        utc = default;
        return !string.IsNullOrWhiteSpace(value)
               && DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out utc);
    }

    private static DateTime ToSeattle(DateTime utc) =>
        DateTime.SpecifyKind(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Seattle.Zone), DateTimeKind.Unspecified);

    private static string Cut(string text)
    {
        if (text.Length <= MaxDescription) return text;
        var cut = text.LastIndexOf(' ', MaxDescription);
        return text[..(cut > 200 ? cut : MaxDescription)].TrimEnd(',', ';', ':') + "…";
    }

    [GeneratedRegex(@"\bdata-project-id\s*=\s*[""'](proj_[A-Za-z0-9]{6,40})[""']", RegexOptions.IgnoreCase)]
    private static partial Regex ProjectAttr();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex Tags();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    private static string Clean(string text) => Whitespace().Replace(text, " ").Trim();
}
