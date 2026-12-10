using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Events.Api.Services.Bot;

// Reads a location's own website (e.g. an events page) as plain text plus its image links.
public partial class WebPageReader(HttpClient http)
{
    private const int MaxHtmlChars = 2_000_000;
    private const int MaxTextChars = 60_000;

    /// <summary>Downloads a page's HTML (and the address it ended up at, after redirects).</summary>
    public async Task<(string Html, Uri BaseUri)> FetchAsync(string url, CancellationToken ct)
    {
        using var response = await http.GetAsync(url, ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new BotSourceException($"The page answered {(int)response.StatusCode} {response.ReasonPhrase}.");
        }

        var html = await response.Content.ReadAsStringAsync(ct);
        if (html.Length > MaxHtmlChars) html = html[..MaxHtmlChars];
        return (html, response.RequestMessage?.RequestUri ?? new Uri(url));
    }

    /// <summary>The page as plain text plus image links, for Claude.</summary>
    public static SourcePost ToPost(string url, string html, Uri baseUri)
    {
        var text = PageText(html);
        if (text.Length > MaxTextChars) text = text[..MaxTextChars];
        var images = ImageUrls(html, baseUri);

        // The page is read again only when its text or images change.
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{url}\n{text}\n{string.Join('\n', images)}")));
        return new SourcePost($"web:{hash[..40].ToLowerInvariant()}", url, null, text, images);
    }

    [GeneratedRegex(@"<script[^>]*application/ld\+json[^>]*>(.*?)</script>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex JsonLd();

    [GeneratedRegex(@"<(script|style|noscript|svg|template)\b.*?</\1\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Hidden();

    [GeneratedRegex(@"<!--.*?-->", RegexOptions.Singleline)]
    private static partial Regex Comments();

    [GeneratedRegex(@"<\s*(br|/p|/div|/li|/h[1-6]|/tr|/td|/section|/article|/header|/footer)\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex Breaks();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex Tags();

    [GeneratedRegex(@"[ \t\f\v ]+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"<img\b[^>]*?\bsrc\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase)]
    private static partial Regex Img();

    [GeneratedRegex(@"logo|icon|sprite|spacer|pixel|badge|avatar|emoji|\.svg", RegexOptions.IgnoreCase)]
    private static partial Regex NotAFlyer();

    private static string PageText(string html)
    {
        var structured = string.Join("\n", JsonLd().Matches(html).Select(m => m.Groups[1].Value.Trim()));

        var s = Comments().Replace(html, " ");
        s = Hidden().Replace(s, " ");
        s = Breaks().Replace(s, "\n");
        s = Tags().Replace(s, " ");
        s = WebUtility.HtmlDecode(s);
        s = Spaces().Replace(s, " ");
        s = string.Join('\n', s.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0));

        return structured.Length > 0 ? $"{s}\n\nStructured data on the page:\n{structured}" : s;
    }

    private static List<string> ImageUrls(string html, Uri baseUri) =>
        Img().Matches(html)
            .Select(m => WebUtility.HtmlDecode(m.Groups[1].Value.Trim()))
            .Select(src => Uri.TryCreate(baseUri, src, out var uri) ? uri : null)
            .Where(uri => uri is not null && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            .Select(uri => uri!.AbsoluteUri)
            .Where(src => !NotAFlyer().IsMatch(src))
            .Distinct()
            .Take(10)
            .ToList();
}
