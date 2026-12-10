using System.Text.Json.Nodes;

namespace Events.Api.Services.Bot;

/// <summary>A web page to read events from.</summary>
/// <param name="Key">Unique id for "already read" tracking: web:hash of the url and page.</param>
/// <param name="Published">When it was posted, if known.</param>
public record SourcePost(string Key, string Url, DateTimeOffset? Published, string Text, IReadOnlyList<string> ImageUrls);

/// <summary>A location's events page couldn't be read (bad link, page down…).</summary>
public class BotSourceException(string message) : Exception(message);

public static class Seattle
{
    public static readonly TimeZoneInfo Zone = FindZone();

    public static DateTime Now =>
        DateTime.SpecifyKind(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, Zone), DateTimeKind.Unspecified);

    public static DateOnly Today => DateOnly.FromDateTime(Now);

    private static TimeZoneInfo FindZone()
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById("America/Los_Angeles");
        }
        catch (TimeZoneNotFoundException)
        {
            return TimeZoneInfo.FindSystemTimeZoneById("Pacific Standard Time");
        }
    }
}

internal static class JsonRead
{
    public static string? Str(JsonNode? node) =>
        node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    public static int? Int(JsonNode? node)
    {
        if (node is not JsonValue v) return null;
        if (v.TryGetValue<int>(out var i)) return i;
        if (v.TryGetValue<double>(out var d)) return (int)d;
        return null;
    }

    public static bool? Bool(JsonNode? node) =>
        node is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;
}
