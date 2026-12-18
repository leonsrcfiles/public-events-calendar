using System.Text.RegularExpressions;

namespace Events.Api.Services.Bot;

// An Instagram account name as the bot uses it: lowercase, no "@", e.g. "ponyseattle".
public static partial class InstagramHandle
{
    public const int MaxLength = 30;

    /// <summary>"@PonySeattle", "ponyseattle" or "https://www.instagram.com/ponyseattle/" → "ponyseattle"; "" when blank.
    /// Null when it isn't an Instagram account name or link.</summary>
    public static string? Normalize(string? value)
    {
        var s = (value ?? string.Empty).Trim();
        if (s.Length == 0) return string.Empty;

        if (Uri.TryCreate(s, UriKind.Absolute, out var uri))
        {
            if (!IsInstagramHost(uri.Host)) return null;
            s = uri.AbsolutePath.Trim('/').Split('/')[0];
        }
        else if (s.Contains("instagram.com", StringComparison.OrdinalIgnoreCase))
        {
            s = s[(s.IndexOf("instagram.com", StringComparison.OrdinalIgnoreCase) + "instagram.com".Length)..].Trim('/').Split('/')[0];
        }

        s = s.TrimStart('@').ToLowerInvariant();
        return Valid().IsMatch(s) && !Reserved.Contains(s) ? s : null;
    }

    /// <summary>The account in a location's public link, when that link is an Instagram profile; else "".</summary>
    public static string FromProfileLink(string? url) =>
        Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri) && IsInstagramHost(uri.Host)
            ? Normalize(url) ?? string.Empty
            : string.Empty;

    /// <summary>True for any instagram.com address (a post, a reel, a profile).</summary>
    public static bool IsInstagramUrl(string? url) =>
        Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri) && IsInstagramHost(uri.Host);

    private static bool IsInstagramHost(string host) =>
        host.Equals("instagram.com", StringComparison.OrdinalIgnoreCase)
        || host.EndsWith(".instagram.com", StringComparison.OrdinalIgnoreCase);

    // Instagram paths that aren't accounts.
    private static readonly HashSet<string> Reserved = ["p", "reel", "reels", "explore", "stories", "accounts", "tv", "direct"];

    [GeneratedRegex(@"^[a-z0-9._]{1,30}$")]
    private static partial Regex Valid();
}
