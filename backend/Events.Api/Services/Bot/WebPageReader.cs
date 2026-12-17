namespace Events.Api.Services.Bot;

// Downloads a location's own website (e.g. an events page) for the bot's readers.
public class WebPageReader(HttpClient http)
{
    private const int MaxHtmlChars = 2_000_000;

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
}
