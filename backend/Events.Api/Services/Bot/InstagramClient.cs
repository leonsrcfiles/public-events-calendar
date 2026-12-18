using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using static Events.Api.Services.Bot.JsonRead;

namespace Events.Api.Services.Bot;

/// <summary>A recent Instagram post. Posted is Seattle time.</summary>
public record InstagramPost(string Id, string Caption, DateTime Posted, string Permalink, string MediaType, string ImageUrl);

/// <summary>Instagram (Meta's Graph API) refused. StopRun: every account would fail the same way (bad or expired token…).</summary>
public class InstagramException(string message, bool stopRun) : Exception(message)
{
    public bool StopRun { get; } = stopRun;
}

// Reads other accounts' recent posts with Instagram's Business Discovery API (Instagram API with Facebook Login),
// through the calendar's own Instagram professional account. Only business/creator accounts are readable, and
// Meta returns nothing for age-restricted ones. Setup: docs/EVENT_BOT_SETUP.md ("Instagram").
public partial class InstagramClient(HttpClient http, IOptionsMonitor<EventBotOptions> options, ILogger<InstagramClient> logger)
{
    private const string Host = "https://graph.facebook.com";
    private string? ownAccountId;

    private InstagramOptions O => options.CurrentValue.Instagram;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(O.AccessToken);

    /// <summary>The account's most recent posts (newest first), up to PostsPerAccount and no older than MaxPostAgeDays.</summary>
    public async Task<List<InstagramPost>> RecentPostsAsync(string username, CancellationToken ct)
    {
        var me = await OwnAccountIdAsync(ct);
        var limit = Math.Clamp(O.PostsPerAccount, 1, 50);
        var fields = $"business_discovery.username({username}){{username,media.limit({limit}){{id,caption,timestamp,permalink,media_type,media_url,thumbnail_url}}}}";
        var json = await GetAsync($"{me}?fields={Uri.EscapeDataString(fields)}", ct, username);

        var media = json["business_discovery"]?["media"]?["data"] as JsonArray;
        if (json["business_discovery"] is null)
        {
            throw new InstagramException(
                $"Instagram returned nothing for @{username}. It may be age-restricted or a personal (not business/creator) account.", false);
        }

        var oldest = Seattle.Now.AddDays(-Math.Max(1, O.MaxPostAgeDays));
        var posts = new List<InstagramPost>();
        foreach (var item in media ?? new JsonArray())
        {
            if (item is null) continue;
            var posted = ParseTime(Str(item["timestamp"]));
            if (posted is null || posted < oldest) continue;
            var type = Str(item["media_type"]) ?? "";
            // A video's flyer is its cover picture; Meta leaves media_url out of some videos (licensed music).
            var image = type == "VIDEO" ? Str(item["thumbnail_url"]) : Str(item["media_url"]);
            posts.Add(new InstagramPost(
                Str(item["id"]) ?? "",
                Str(item["caption"]) ?? "",
                posted.Value,
                Str(item["permalink"]) ?? $"https://www.instagram.com/{username}/",
                type,
                image ?? ""));
        }
        return posts;
    }

    // The calendar's own Instagram professional account, which Business Discovery is called through.
    // A Page token: "me" is the Page, so its linked account is read directly. A user or system user token: "me" is
    // the person, so the account is found through the Pages they manage.
    private async Task<string> OwnAccountIdAsync(CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(O.UserId)) return O.UserId.Trim();
        if (ownAccountId is not null) return ownAccountId;

        InstagramException? pageError = null;
        try
        {
            var page = await GetAsync("me?fields=name,instagram_business_account{id,username}", ct, null);
            if (Str(page["instagram_business_account"]?["id"]) is { Length: > 0 } pageAccount)
            {
                logger.LogInformation("Instagram: reading through @{Username} (account {Id}, Page token)",
                    Str(page["instagram_business_account"]?["username"]), pageAccount);
                return ownAccountId = pageAccount;
            }
        }
        catch (InstagramException ex) when (!ex.StopRun)
        {
            // Not a Page token ("instagram_business_account" isn't a field of a user): look through their Pages.
            pageError = ex;
        }

        JsonNode json;
        try
        {
            json = await GetAsync("me/accounts?fields=name,instagram_business_account{id,username}", ct, null);
        }
        catch (InstagramException ex) when (!ex.StopRun && ex.Message.Contains("(accounts)"))
        {
            // A Page token (Pages have no "accounts"), so the first answer is the one that explains the problem.
            throw new InstagramException(
                "The token is a Page token, but Instagram wouldn't say which Instagram account is linked to the Page" +
                (pageError is null ? " (the Page has none linked)" : $": {pageError.Message.Replace("Instagram refused: ", "")}") +
                ". Check the token has pages_read_engagement and the Page is linked to the calendar's Instagram account.",
                stopRun: true);
        }
        foreach (var page in json["data"] as JsonArray ?? new JsonArray())
        {
            if (Str(page?["instagram_business_account"]?["id"]) is { Length: > 0 } id)
            {
                logger.LogInformation("Instagram: reading through @{Username} (account {Id})",
                    Str(page?["instagram_business_account"]?["username"]), id);
                return ownAccountId = id;
            }
        }
        throw new InstagramException(
            "The Instagram token works, but no Facebook Page it can see has an Instagram professional account linked. " +
            "Link the calendar's Instagram account to its Facebook Page (see docs/EVENT_BOT_SETUP.md).", true);
    }

    private async Task<JsonNode> GetAsync(string pathAndQuery, CancellationToken ct, string? username)
    {
        var separator = pathAndQuery.Contains('?') ? '&' : '?';
        var url = $"{Host}/{O.ApiVersion.Trim('/')}/{pathAndQuery}{separator}access_token={Uri.EscapeDataString(O.AccessToken.Trim())}";
        using var response = await http.GetAsync(url, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        JsonNode? json = null;
        try
        {
            json = JsonNode.Parse(body);
        }
        catch (System.Text.Json.JsonException)
        {
        }

        if (response.IsSuccessStatusCode && json is not null) return json;

        var error = json?["error"];
        var code = Int(error?["code"]);
        var message = Str(error?["error_user_msg"]) ?? Str(error?["message"]) ?? $"HTTP {(int)response.StatusCode}";
        // Never log the token: Meta's messages don't contain it, and the URL isn't logged.
        logger.LogWarning("Instagram API error {Code} for {Account}: {Message}", code, username ?? "(own account)", message);

        // 190: bad/expired token; 10, 200-299: missing permission; 4, 17, 32, 613: rate limits. All accounts fail alike.
        if (code is 190 or 10 or 4 or 17 or 32 or 613 or (>= 200 and <= 299))
        {
            throw new InstagramException(code == 190
                ? "The Instagram token was refused (expired or revoked). Make a new one (see docs/EVENT_BOT_SETUP.md)."
                : $"Instagram refused: {message}", stopRun: true);
        }
        throw new InstagramException(username is null
            ? $"Instagram refused: {message}"
            : $"Instagram couldn't read @{username}: {message} (It may be age-restricted, private, a personal account, or renamed.)",
            stopRun: false);
    }

    // "2026-12-16T22:00:00+0000" → Seattle time.
    private static DateTime? ParseTime(string? value)
    {
        if (string.IsNullOrEmpty(value)) return null;
        var fixedOffset = OffsetWithoutColon().Replace(value, "$1:$2");
        if (!DateTimeOffset.TryParse(fixedOffset, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t)) return null;
        return DateTime.SpecifyKind(TimeZoneInfo.ConvertTime(t, Seattle.Zone).DateTime, DateTimeKind.Unspecified);
    }

    [GeneratedRegex(@"([+-]\d{2})(\d{2})$")]
    private static partial Regex OffsetWithoutColon();
}
