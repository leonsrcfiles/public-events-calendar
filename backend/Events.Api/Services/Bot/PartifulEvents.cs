using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AngleSharp.Html.Parser;

namespace Events.Api.Services.Bot;

/// <summary>A link from a venue's events page to one Partiful event, with the venue's own flyer for it (if any).</summary>
public sealed record PartifulLink(string Url, string FallbackImageUrl);

// Some venues' events pages are just flyers that link to Partiful (e.g. The Seattle Eagle,
// http://www.seattleeagle.com/Events.html). Each Partiful event page carries its details in the HTML, in
// <script id="__NEXT_DATA__"> (props.pageProps.event: title, startDate/endDate in UTC, description, visibility,
// status), plus an og:image flyer. So the bot follows the links and reads each event: no Claude needed.
// Partiful's robots.txt only blocks AI-training crawlers.
public static partial class PartifulEvents
{
    /// <summary>At most this many Partiful events are read per check of one page.</summary>
    public const int MaxEvents = 40;

    private const int MaxDescription = 600;

    /// <summary>The Partiful event links on a page, in page order, without repeats.</summary>
    public static List<PartifulLink> FindLinks(string html, Uri baseUri)
    {
        var doc = new HtmlParser().ParseDocument(html);
        var links = new List<PartifulLink>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var a in doc.QuerySelectorAll("a[href]"))
        {
            if (!Uri.TryCreate(baseUri, a.GetAttribute("href")!.Trim(), out var uri)) continue;
            var id = EventId(uri);
            if (id is null || !seen.Add(id)) continue;

            var img = a.QuerySelector("img");
            var src = img?.GetAttribute("data-src") ?? img?.GetAttribute("src");
            var fallback = !string.IsNullOrWhiteSpace(src) && Uri.TryCreate(baseUri, src.Trim(), out var imgUri)
                           && (imgUri.Scheme == Uri.UriSchemeHttp || imgUri.Scheme == Uri.UriSchemeHttps)
                ? imgUri.AbsoluteUri
                : string.Empty;
            links.Add(new PartifulLink($"https://partiful.com/e/{id}", fallback));
        }
        return links;
    }

    /// <summary>
    /// The event on a Partiful event page, or null when the page has no event data or the event isn't public
    /// and published (private and cancelled events don't belong on a public calendar).
    /// </summary>
    public static FoundEvent? Parse(string html, PartifulLink link)
    {
        var json = NextData().Match(html);
        if (!json.Success) return null;

        JsonNode? ev;
        try
        {
            ev = JsonNode.Parse(json.Groups[1].Value)?["props"]?["pageProps"]?["event"];
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
        if (ev is null) return null;

        var status = JsonRead.Str(ev["status"]);
        var visibility = JsonRead.Str(ev["visibility"]);
        if (status is not null && status != "PUBLISHED") return null;
        if (visibility is not null && visibility != "public") return null;

        var title = Clean(JsonRead.Str(ev["title"]));
        if (title.Length == 0 || !TryParseUtc(JsonRead.Str(ev["startDate"]), out var startUtc)) return null;
        DateTime? end = TryParseUtc(JsonRead.Str(ev["endDate"]), out var endUtc) && endUtc > startUtc ? ToSeattle(endUtc) : null;

        var notes = new List<string> { "Read from the event's Partiful page." };
        var place = Clean(JsonRead.Str(ev["locationInfo"]?["mapsInfo"]?["name"]));
        if (place.Length > 0) notes.Add($"Partiful lists the place as {place}.");

        return new FoundEvent(
            Title: title,
            Venue: string.Empty,
            Start: ToSeattle(startUtc),
            End: end,
            TimeStated: true,
            Category: string.Empty,
            Description: Cut(Clean(JsonRead.Str(ev["description"]))),
            ImageNumber: 0,
            Confidence: "high",
            Notes: string.Join(' ', notes),
            ImageUrl: FlyerUrl(html) is { Length: > 0 } flyer ? flyer : link.FallbackImageUrl,
            Link: link.Url);
    }

    // https://partiful.com/e/AbC123 (or www.partiful.com, with ?query or a trailing slash) -> AbC123
    private static string? EventId(Uri uri)
    {
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return null;
        if (!uri.Host.Equals("partiful.com", StringComparison.OrdinalIgnoreCase)
            && !uri.Host.Equals("www.partiful.com", StringComparison.OrdinalIgnoreCase)) return null;
        var m = EventPath().Match(uri.AbsolutePath);
        return m.Success ? m.Groups[1].Value : null;
    }

    // Partiful's own preview image: the event's flyer, already resized (…?w=1000&h=1546&fit=clip).
    private static string FlyerUrl(string html)
    {
        var m = OgImage().Match(html);
        if (!m.Success) return string.Empty;
        var url = WebUtility.HtmlDecode(m.Groups[1].Value.Trim());
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps ? uri.AbsoluteUri : string.Empty;
    }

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

    [GeneratedRegex(@"^/e/([A-Za-z0-9_-]{6,40})/?$")]
    private static partial Regex EventPath();

    [GeneratedRegex(@"<script[^>]*\bid\s*=\s*[""']__NEXT_DATA__[""'][^>]*>(.*?)</script>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex NextData();

    [GeneratedRegex(@"<meta[^>]*\bproperty\s*=\s*[""']og:image[""'][^>]*\bcontent\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase)]
    private static partial Regex OgImage();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    private static string Clean(string? text) => Whitespace().Replace(text ?? string.Empty, " ").Trim();
}
