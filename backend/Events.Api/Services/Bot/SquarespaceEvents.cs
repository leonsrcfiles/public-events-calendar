using System.Globalization;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using Events.Api.Data;
using Microsoft.AspNetCore.WebUtilities;

namespace Events.Api.Services.Bot;

// Reads the events list that Squarespace sites show (e.g. https://www.kremwerk.com/upcoming) straight from the
// page's HTML: no Claude needed. Each upcoming event is an <article class="eventlist-event--upcoming"> with a title
// link, a "Google Calendar" link holding exact UTC start/end times, the room, categories, a thumbnail and a description.
public static partial class SquarespaceEvents
{
    private const int MaxDescription = 600;

    // Squarespace genre tags that mean a dance night, mapped to the calendar's DANCE category when it exists.
    private static readonly string[] DanceWords =
        ["techno", "house", "ukg", "garage", "dnb", "drum", "bass", "disco", "dance", "electronic", "trance", "edm", "club", "dj"];

    /// <summary>True when the page has a Squarespace events list with upcoming events.</summary>
    public static bool LooksLikeEventList(string html) =>
        html.Contains("eventlist-event--upcoming", StringComparison.Ordinal);

    /// <param name="categories">The calendar's category names, to map the site's tags onto.</param>
    public static List<FoundEvent> Parse(string html, Uri baseUri, IReadOnlyList<string> categories)
    {
        var doc = new HtmlParser().ParseDocument(html);
        var found = new List<FoundEvent>();

        foreach (var article in doc.QuerySelectorAll("article.eventlist-event--upcoming"))
        {
            var titleLink = article.QuerySelector("a.eventlist-title-link") ?? article.QuerySelector(".eventlist-title a");
            var title = Clean(titleLink?.TextContent ?? article.QuerySelector(".eventlist-title")?.TextContent);
            if (title.Length == 0) continue;

            var times = TimesFromCalendarLink(article) ?? TimesFromPage(article);
            if (times is null) continue;
            var (start, end, timeStated) = times.Value;

            var room = Clean(article.QuerySelector(".eventlist-meta-address")?.TextContent?.Replace("(map)", ""));
            var tags = article.QuerySelectorAll(".eventlist-cats a").Select(a => Clean(a.TextContent)).Where(t => t.Length > 0).ToList();

            var description = Description(article);
            if (room.Length > 0) description = $"Room: {room}. {description}".Trim();

            var notes = new List<string>();
            if (!timeStated) notes.Add("Time not stated.");
            if (tags.Count > 0) notes.Add($"Tagged on the site: {string.Join(", ", tags)}.");

            found.Add(new FoundEvent(
                Title: title,
                Venue: string.Empty,
                Start: start,
                End: end,
                TimeStated: timeStated,
                Category: PickCategory(tags, categories),
                Description: description,
                ImageNumber: 0,
                Confidence: "high",
                Notes: string.Join(' ', notes),
                ImageUrl: ImageUrl(article, baseUri),
                Link: Absolute(baseUri, titleLink?.GetAttribute("href"))));
        }
        return found;
    }

    // The "Google Calendar" export link: ...&dates=20261211T023000Z/20261211T050000Z (UTC), or 20261210/20261211 for all-day.
    private static (DateTime Start, DateTime? End, bool TimeStated)? TimesFromCalendarLink(IElement article)
    {
        var href = article.QuerySelector("a.eventlist-meta-export-google")?.GetAttribute("href");
        if (href is null || !Uri.TryCreate(href, UriKind.Absolute, out var uri)) return null;
        var dates = QueryHelpers.ParseQuery(uri.Query).TryGetValue("dates", out var value) ? value.ToString() : null;
        var parts = dates?.Split('/');
        if (parts is null || parts.Length == 0) return null;

        if (TryParseUtc(parts[0], out var startUtc))
        {
            DateTime? end = parts.Length > 1 && TryParseUtc(parts[1], out var endUtc) && endUtc > startUtc ? ToSeattle(endUtc) : null;
            return (ToSeattle(startUtc), end, true);
        }
        if (DateTime.TryParseExact(parts[0], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
        {
            return (DateTime.SpecifyKind(day.AddHours(21), DateTimeKind.Unspecified), null, false);
        }
        return null;
    }

    // Fallback: <time class="event-date" datetime="2026-12-10"> plus a start time like "6:30 PM".
    private static (DateTime Start, DateTime? End, bool TimeStated)? TimesFromPage(IElement article)
    {
        var dates = article.QuerySelectorAll("time.event-date").Select(t => t.GetAttribute("datetime")).ToList();
        if (dates.Count == 0 || !DateTime.TryParseExact(dates[0], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
        {
            return null;
        }

        var timeText = Clean((article.QuerySelector(".event-time-localized-start") ?? article.QuerySelector(".event-time-localized")
            ?? article.QuerySelector(".event-time-12hr-start") ?? article.QuerySelector(".event-time-12hr"))?.TextContent);
        if (DateTime.TryParse(timeText, CultureInfo.GetCultureInfo("en-US"), DateTimeStyles.NoCurrentDateDefault, out var time))
        {
            return (DateTime.SpecifyKind(day.Date + time.TimeOfDay, DateTimeKind.Unspecified), null, true);
        }
        return (DateTime.SpecifyKind(day.AddHours(21), DateTimeKind.Unspecified), null, false);
    }

    private static bool TryParseUtc(string value, out DateTime utc) =>
        DateTime.TryParseExact(value, "yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out utc);

    private static DateTime ToSeattle(DateTime utc) =>
        DateTime.SpecifyKind(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Seattle.Zone), DateTimeKind.Unspecified);

    // A listed category whose name matches a site tag; else DANCE (if listed) for music-genre tags; else none.
    private static string PickCategory(List<string> tags, IReadOnlyList<string> categories)
    {
        foreach (var tag in tags)
        {
            var name = EventLimits.NormalizeCategory(tag);
            if (categories.Contains(name)) return name;
        }
        var dance = categories.FirstOrDefault(c => c == "DANCE");
        if (dance is not null && tags.Any(t => DanceWords.Any(w => t.Contains(w, StringComparison.OrdinalIgnoreCase)))) return dance;
        return string.Empty;
    }

    private static string Description(IElement article)
    {
        var block = article.QuerySelector(".eventlist-excerpt") ?? article.QuerySelector(".eventlist-description");
        if (block is null) return string.Empty;

        var copy = (IElement)block.Clone();
        foreach (var junk in copy.QuerySelectorAll("style, script, noscript, .sqs-block-button, figure").ToList()) junk.Remove();
        // Paragraphs and line breaks would otherwise run together ("Anniversary!Emergence").
        foreach (var el in copy.QuerySelectorAll("p, div, br, li, h1, h2, h3, h4, h5, h6").ToList())
        {
            el.Insert(AdjacentPosition.AfterEnd, " ");
        }
        var text = Clean(Dashes().Replace(copy.TextContent, " "));
        if (text.Length <= MaxDescription) return text;

        var cut = text.LastIndexOf(' ', MaxDescription);
        return text[..(cut > 200 ? cut : MaxDescription)].TrimEnd(',', ';', ':') + "…";
    }

    private static string ImageUrl(IElement article, Uri baseUri)
    {
        var img = article.QuerySelector("img.eventlist-thumbnail") ?? article.QuerySelector(".eventlist-column-thumbnail img");
        var src = img?.GetAttribute("data-image") ?? img?.GetAttribute("data-src") ?? img?.GetAttribute("src");
        var url = Absolute(baseUri, src);
        // Squarespace serves smaller versions on request; 1000px is plenty for the event popup.
        if (url.Contains("squarespace-cdn.com", StringComparison.OrdinalIgnoreCase) && !url.Contains('?')) url += "?format=1000w";
        return url;
    }

    private static string Absolute(Uri baseUri, string? href) =>
        !string.IsNullOrWhiteSpace(href) && Uri.TryCreate(baseUri, href.Trim(), out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            ? uri.AbsoluteUri
            : string.Empty;

    [GeneratedRegex(@"[-–—_=*]{4,}")]
    private static partial Regex Dashes();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    private static string Clean(string? text) => Whitespace().Replace(text ?? string.Empty, " ").Trim();
}
