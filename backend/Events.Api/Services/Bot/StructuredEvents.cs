using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;

namespace Events.Api.Services.Bot;

// Reads schema.org Event data that many sites put in their pages for search engines:
// <script type="application/ld+json">{"@type": "Event", "name": …, "startDate": …, "offers": {"url": …}}</script>.
// Massive's calendar (https://www.massive.club/calendar, a Webflow site) has one per event card.
//
// Some sites (Massive included) give only a date ("Dec 10, 2026") in that data. When a page lists several events,
// the time is then taken from the event's own card around the script (Massive: a hidden "Dec 10, 2026 8:00 PM").
//
// Classes count too: a schema.org Course with its dates in hasCourseInstance (Opendate, The Vera Project's classes).
public static partial class StructuredEvents
{
    private const int MaxDescription = 600;

    private static readonly JsonDocumentOptions JsonOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-US");

    /// <summary>The schema.org events on the page (cancelled ones left out); empty when it has none.</summary>
    public static List<FoundEvent> Parse(string html, Uri baseUri)
    {
        var doc = new HtmlParser().ParseDocument(html);
        var scripts = doc.QuerySelectorAll("script[type]")
            .Where(s => s.GetAttribute("type")!.Contains("ld+json", StringComparison.OrdinalIgnoreCase))
            .ToList();

        var events = new List<(JsonObject Data, IElement Script)>();
        foreach (var script in scripts)
        {
            JsonNode? root;
            try
            {
                root = JsonNode.Parse(script.TextContent, documentOptions: JsonOptions);
            }
            catch (JsonException)
            {
                continue; // broken data on the site: skip it
            }
            foreach (var item in EventObjects(root)) events.Add((item, script));
        }

        // With several events, each script sits in its own card; a lone event's "card" could be the whole page.
        var useCards = events.Count >= 2;
        var found = new List<FoundEvent>();
        foreach (var (data, script) in events)
        {
            if (Str(data["eventStatus"]) is { } status && status.Contains("Cancelled", StringComparison.OrdinalIgnoreCase)) continue;

            var title = Clean(WebUtility.HtmlDecode(Str(data["name"])));
            if (title.Length == 0 || !TryReadDate(Str(data["startDate"]), out var start, out var startHasTime)) continue;

            var timeStated = startHasTime;
            if (!startHasTime && useCards && RegularNights.ReadTimes(CardText(script)) is { } cardTimes)
            {
                start = start.Date + cardTimes.Start.ToTimeSpan();
                timeStated = true;
            }
            if (!timeStated) start = start.Date.AddHours(21);

            // An end is only useful with a time; "endDate": "Dec 11, 2026" says nothing about when it ends.
            DateTime? end = TryReadDate(Str(data["endDate"]), out var e, out var endHasTime) && endHasTime && e > start ? e : null;

            var offer = FirstObject(data["offers"]);
            var link = Absolute(baseUri, Str(offer?["url"]) ?? Str(data["url"]));

            var isClass = Str(data["@type"]) == CourseInstance;
            var notes = new List<string> { isClass ? "Read from the class's own page." : "Read from the page's event data." };
            if (!timeStated) notes.Add("Time not stated (9 PM used).");
            if (Str(offer?["price"]) is { Length: > 0 } price
                && decimal.TryParse(price, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount) && amount > 0)
            {
                var ticket = Clean(Str(offer?["name"]));
                notes.Add($"Tickets from ${amount:0.00}{(ticket.Length > 0 ? $" ({ticket})" : "")}.");
            }
            if (Str(data["eventStatus"]) is { } s2 && s2.Contains("Postponed", StringComparison.OrdinalIgnoreCase))
            {
                notes.Add("The site marks it as postponed.");
            }
            if (isClass && Str(offer?["availability"]) is { } availability
                && availability.EndsWith("SoldOut", StringComparison.OrdinalIgnoreCase))
            {
                notes.Add("The site marks it as sold out.");
            }

            found.Add(new FoundEvent(
                Title: title,
                Venue: isClass ? Clean(WebUtility.HtmlDecode(Str(FirstObject(data["location"])?["name"]))) : string.Empty,
                Start: DateTime.SpecifyKind(start, DateTimeKind.Unspecified),
                End: end is null ? null : DateTime.SpecifyKind(end.Value, DateTimeKind.Unspecified),
                TimeStated: timeStated,
                Category: string.Empty,
                Description: Cut(Clean(WebUtility.HtmlDecode(StripTags(Str(data["description"]))))),
                ImageNumber: 0,
                Confidence: "high",
                Notes: string.Join(' ', notes),
                ImageUrl: Absolute(baseUri, ImageOf(data["image"])),
                Link: link,
                SeparateDates: isClass));
        }
        return found;
    }

    // An Event object, an array of them, or a {"@graph": [...]}. Subtypes count: MusicEvent, DanceEvent, SocialEvent…
    private static IEnumerable<JsonObject> EventObjects(JsonNode? node)
    {
        switch (node)
        {
            case JsonArray array:
                foreach (var item in array)
                {
                    foreach (var e in EventObjects(item)) yield return e;
                }
                break;
            case JsonObject obj:
                if (IsEvent(obj["@type"])) yield return obj;
                else if (Str(obj["@type"]) is { } type && type[(type.LastIndexOf('/') + 1)..] == "Course")
                {
                    foreach (var e in ClassDates(obj)) yield return e;
                }
                else if (obj["@graph"] is { } graph)
                {
                    foreach (var e in EventObjects(graph)) yield return e;
                }
                break;
        }
    }

    private const string CourseInstance = "CourseInstance";

    // A Course's dates, each as if it were an event: the date's own fields, with the course's name, text and picture.
    private static IEnumerable<JsonObject> ClassDates(JsonObject course)
    {
        IEnumerable<JsonObject> dates = course["hasCourseInstance"] switch
        {
            JsonObject one => [one],
            JsonArray several => several.OfType<JsonObject>(),
            _ => [],
        };
        foreach (var date in dates)
        {
            var copy = new JsonObject();
            foreach (var (key, value) in date) copy[key] = value?.DeepClone();
            foreach (var key in new[] { "name", "description", "image" })
            {
                if (course[key] is { } value) copy[key] = value.DeepClone();
            }
            if (copy["url"] is null && course["url"] is { } url) copy["url"] = url.DeepClone();
            copy["@type"] = CourseInstance;
            yield return copy;
        }
    }

    private static bool IsEvent(JsonNode? type) => type switch
    {
        JsonValue v when v.TryGetValue<string>(out var t) => IsEventType(t),
        JsonArray a => a.Any(x => x is JsonValue v && v.TryGetValue<string>(out var t) && IsEventType(t)),
        _ => false,
    };

    private static bool IsEventType(string type)
    {
        var t = type.Trim();
        var slash = t.LastIndexOf('/');
        if (slash >= 0) t = t[(slash + 1)..]; // "https://schema.org/Event"
        return t.EndsWith("Event", StringComparison.Ordinal) && t != "EventSeries";
    }

    /// <summary>
    /// Reads "2026-12-10T20:00:00-08:00" (moved to Seattle time), "2026-12-10T20:00", "2026-12-10" or "Dec 10, 2026".
    /// </summary>
    private static bool TryReadDate(string? value, out DateTime result, out bool hasTime)
    {
        result = default;
        hasTime = false;
        if (string.IsNullOrWhiteSpace(value)) return false;
        var text = value.Trim();
        hasTime = text.Contains(':');

        if (HasOffset().IsMatch(text)
            && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var withOffset))
        {
            result = TimeZoneInfo.ConvertTime(withOffset, Seattle.Zone).DateTime;
            return true;
        }
        if (DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out result)
            || DateTime.TryParse(text, English, DateTimeStyles.None, out result))
        {
            return true;
        }
        hasTime = false;
        return false;
    }

    // The text of the event's own card: the largest block around the script that holds no other event script.
    private static string CardText(IElement script)
    {
        var card = script.ParentElement;
        if (card is null) return string.Empty;
        while (card.ParentElement is { } parent && LdScriptCount(parent) == 1) card = parent;

        var copy = (IElement)card.Clone();
        foreach (var junk in copy.QuerySelectorAll("script, style, noscript").ToList()) junk.Remove();
        foreach (var el in copy.QuerySelectorAll("div, p, br, li, span").ToList()) el.Insert(AdjacentPosition.AfterEnd, " ");
        return Clean(copy.TextContent);
    }

    private static int LdScriptCount(IElement element) =>
        element.QuerySelectorAll("script[type]").Count(s => s.GetAttribute("type")!.Contains("ld+json", StringComparison.OrdinalIgnoreCase));

    // "image": "https://…", ["https://…"], or {"@type": "ImageObject", "url": "https://…"}
    private static string? ImageOf(JsonNode? node) => node switch
    {
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        JsonArray a => a.Select(ImageOf).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s)),
        JsonObject o => Str(o["url"]) ?? Str(o["contentUrl"]),
        _ => null,
    };

    private static JsonObject? FirstObject(JsonNode? node) => node switch
    {
        JsonObject o => o,
        JsonArray a => a.OfType<JsonObject>().FirstOrDefault(),
        _ => null,
    };

    private static string? Str(JsonNode? node) =>
        node is JsonValue v && v.TryGetValue<string>(out var s) ? s
        : node is JsonValue n && n.TryGetValue<double>(out var d) ? d.ToString(CultureInfo.InvariantCulture)
        : null;

    private static string Absolute(Uri baseUri, string? href) =>
        !string.IsNullOrWhiteSpace(href) && Uri.TryCreate(baseUri, WebUtility.HtmlDecode(href.Trim()), out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            ? uri.AbsoluteUri
            : string.Empty;

    private static string Cut(string text)
    {
        if (text.Length <= MaxDescription) return text;
        var cut = text.LastIndexOf(' ', MaxDescription);
        return text[..(cut > 200 ? cut : MaxDescription)].TrimEnd(',', ';', ':') + "…";
    }

    private static string StripTags(string? text) => Tags().Replace(text ?? string.Empty, " ");

    [GeneratedRegex(@"(Z|[+-]\d{2}:?\d{2})$", RegexOptions.IgnoreCase)]
    private static partial Regex HasOffset();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex Tags();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    private static string Clean(string? text) => Whitespace().Replace(text ?? string.Empty, " ").Trim();
}
