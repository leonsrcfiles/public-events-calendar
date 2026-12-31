using System.Text.RegularExpressions;
using AngleSharp.Html.Parser;

namespace Events.Api.Services.Bot;

// Some venues' events lists have no event data themselves, but link to a page per event that does (schema.org, read by
// StructuredEvents). Quality Flea Center's https://qualityfleacenter.com/events links to /events/winter-metal-bash…
// Classes work the same way: Opendate's https://app.opendate.io/v/the-vera-project-3469/classes links to /class/sp-101-…
public static partial class EventPageLinks
{
    /// <summary>At most this many event pages are opened per check of one list.</summary>
    public const int MaxPages = 60;

    /// <summary>Give up when this many pages in a row, from the first, have no event data: it's another kind of site.</summary>
    public const int GiveUpAfter = 4;

    /// <summary>Lists show coming events first: once some were found, this many past ones in a row mean the rest is history.</summary>
    public const int StopAfterPast = 5;

    /// <summary>The site's own event pages linked from the list (/events/name, /event/name, /class/name or /classes/name), in page order, without repeats.</summary>
    public static List<string> Find(string html, Uri baseUri)
    {
        var doc = new HtmlParser().ParseDocument(html);
        var links = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in doc.QuerySelectorAll("a[href]"))
        {
            if (!Uri.TryCreate(baseUri, a.GetAttribute("href")!.Trim(), out var uri)) continue;
            if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) continue;
            if (!SameSite(uri.Host, baseUri.Host) || !EventPath().IsMatch(uri.AbsolutePath)) continue;

            var link = uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
            if (link.Equals(baseUri.GetLeftPart(UriPartial.Path).TrimEnd('/'), StringComparison.OrdinalIgnoreCase)) continue;
            if (seen.Add(link)) links.Add(link);
        }
        return links;
    }

    private static bool SameSite(string a, string b) => WithoutWww(a).Equals(WithoutWww(b), StringComparison.OrdinalIgnoreCase);

    private static string WithoutWww(string host) => host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? host[4..] : host;

    [GeneratedRegex(@"^/(?:events?|class(?:es)?)/[^/]+/?$", RegexOptions.IgnoreCase)]
    private static partial Regex EventPath();
}
