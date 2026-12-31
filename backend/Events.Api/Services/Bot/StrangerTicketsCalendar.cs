using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;

namespace Events.Api.Services.Bot;

// Reads a Stranger Tickets calendar page, like The Egyptian's
// https://www.strangertickets.com/189983131/egyptian-2027-calendar: a month grid where each day lists its shows:
//   <div class="calendar-cal-month" id="calendarMonth-2027-01"> … <div class="calendar-cal-day …">
//     <span class="calendar-cal-day-date">2</span> …
//     <div class="calendar-listing"><span class="calendar-info-start-time">9:15pm</span> … <a href="…/events/190127082/alien">ALIEN</a>
// Each show's own page has its poster and description in the og:image and og:description tags.
// A venue's website that links to its calendar works too (https://www.wflmseattle.com/), so next year's is found by itself.
public static partial class StrangerTicketsCalendar
{
    /// <summary>At most this many shows' own pages are opened per check (the rest come in without a poster).</summary>
    public const int MaxPages = 80;

    private const int MaxDescription = 600;

    public static bool LooksLikeCalendar(string html) =>
        html.Contains("calendar-cal-month", StringComparison.Ordinal) && html.Contains("calendar-cal-day-date", StringComparison.Ordinal);

    /// <summary>The Stranger Tickets calendar a page links to, or null. Of several, the one with the latest number (the newest).</summary>
    public static string? FindCalendarLink(string html) =>
        CalendarLink().Matches(WebUtility.HtmlDecode(html))
            .OrderByDescending(m => long.Parse(m.Groups["id"].Value, CultureInfo.InvariantCulture))
            .Select(m => $"https://www.strangertickets.com/{m.Groups["id"].Value}/{m.Groups["name"].Value}")
            .FirstOrDefault();

    /// <summary>The shows on the calendar, without posters or descriptions (see <see cref="AddDetails"/>).</summary>
    public static List<FoundEvent> Parse(string html, Uri baseUri)
    {
        var doc = new HtmlParser().ParseDocument(html);
        var found = new List<FoundEvent>();
        var linksSeen = new HashSet<string>();
        // "The Egyptian Theater (2027 Calendar)": the venue, for a calendar added under Sources (a location's is known).
        var venue = CalendarSuffix().Replace(Clean(doc.QuerySelector("h1")?.TextContent), "").Trim();

        foreach (var month in doc.QuerySelectorAll(".calendar-cal-month"))
        {
            var id = MonthId().Match(month.Id ?? string.Empty);
            if (!id.Success) continue;
            var year = int.Parse(id.Groups["y"].Value, CultureInfo.InvariantCulture);
            var monthNumber = int.Parse(id.Groups["m"].Value, CultureInfo.InvariantCulture);
            if (year is < 2000 or > 2100 || monthNumber is < 1 or > 12) continue;

            foreach (var cell in month.QuerySelectorAll(".calendar-cal-day"))
            {
                if (!int.TryParse(Clean(cell.QuerySelector(".calendar-cal-day-date")?.TextContent), NumberStyles.None,
                        CultureInfo.InvariantCulture, out var day)
                    || day < 1 || day > DateTime.DaysInMonth(year, monthNumber)) continue;

                foreach (var listing in cell.QuerySelectorAll(".calendar-listing"))
                {
                    var a = listing.QuerySelector(".calendar-info-title a") ?? listing.QuerySelector("a[href]");
                    var title = Clean(a?.TextContent);
                    if (title.Length == 0) continue;

                    var time = RegularNights.ReadTimes(Clean(listing.QuerySelector(".calendar-info-start-time")?.TextContent))?.Start;
                    var start = new DateTime(year, monthNumber, day).Add((time ?? new TimeOnly(21, 0)).ToTimeSpan());

                    // One page can sell several dates: the later ones get their date added, so each is its own event.
                    var link = EventLink(baseUri, a?.GetAttribute("href"));
                    if (link.Length > 0 && !linksSeen.Add(link)) link += start.ToString("'#'yyyy-MM-dd-HHmm", CultureInfo.InvariantCulture);

                    found.Add(new FoundEvent(
                        Title: title,
                        Venue: venue,
                        Start: DateTime.SpecifyKind(start, DateTimeKind.Unspecified),
                        End: null,
                        TimeStated: time is not null,
                        Category: string.Empty,
                        Description: string.Empty,
                        ImageNumber: 0,
                        Confidence: "high",
                        Notes: "Read from the venue's Stranger Tickets calendar.",
                        Link: link));
                }
            }
        }
        return found;
    }

    /// <summary>The event with the poster and description from its own page.</summary>
    public static FoundEvent AddDetails(FoundEvent found, string pageHtml)
    {
        var doc = new HtmlParser().ParseDocument(pageHtml);
        string Meta(string property) => doc.QuerySelector($"meta[property='{property}']")?.GetAttribute("content")?.Trim() ?? string.Empty;

        var image = Meta("og:image");
        // The text is HTML-encoded once more on some pages.
        var description = Clean(WebUtility.HtmlDecode(Meta("og:description")));
        if (description.Length > MaxDescription)
        {
            var cut = description.LastIndexOf(' ', MaxDescription);
            description = description[..(cut > 200 ? cut : MaxDescription)].TrimEnd(',', ';', ':') + "…";
        }
        return found with
        {
            Description = description,
            ImageUrl = Uri.TryCreate(image, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps ? uri.AbsoluteUri : string.Empty,
        };
    }

    // The calendar links to thestranger.boldtypetickets.com, the same pages under the ticket company's name.
    private static string EventLink(Uri baseUri, string? href)
    {
        if (string.IsNullOrWhiteSpace(href) || !Uri.TryCreate(baseUri, href.Trim(), out var uri)) return string.Empty;
        var path = EventPath().Match(uri.AbsolutePath);
        return path.Success ? $"https://www.strangertickets.com{path.Value}" : string.Empty;
    }

    [GeneratedRegex(@"https?://(?:www\.)?strangertickets\.com/(?<id>\d{1,18})/(?<name>[a-z0-9-]*calendar[a-z0-9-]*)", RegexOptions.IgnoreCase)]
    private static partial Regex CalendarLink();

    [GeneratedRegex(@"\s*(?:\([^()]*calendar[^()]*\)|(?:\d{4}\s+)?calendar)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex CalendarSuffix();

    [GeneratedRegex(@"^calendarMonth-(?<y>\d{4})-(?<m>\d{1,2})$")]
    private static partial Regex MonthId();

    [GeneratedRegex(@"^/events/\d+(?:/[^/?#]*)?")]
    private static partial Regex EventPath();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    private static string Clean(string? text) => Whitespace().Replace(text ?? string.Empty, " ").Trim();
}
