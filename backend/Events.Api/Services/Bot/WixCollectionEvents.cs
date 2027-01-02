using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Events.Api.Data;
using static Events.Api.Services.Bot.JsonRead;

namespace Events.Api.Services.Bot;

// Reads a Wix site whose events are kept in a Wix data collection, like CC's https://www.ccsseattle.com/calendar.
// The page's HTML carries the collection as data, in <script id="wix-warmup-data">:
//   appsWarmupData.dataBinding.dataStore.recordsByCollectionId.Events.<id> =
//     { title, date: "2027-01-02", startTime: "20:00:00.000", endTime: "02:00:00.000", description, longDiscription (sic),
//       dj, cover: "$5" | "NO", image: "wix:image://v1/<file>/…", eventPageUrl, active, _publishStatus }
// These are Seattle times. The times written in the same HTML are NOT: Wix's server writes them 8 hours early (8 PM as
// "12:00 PM") and the browser corrects them, so they're never read.
// A collection's field names are each site's own, so another Wix site is only read when it uses these.
public static partial class WixCollectionEvents
{
    private const string DataMarker = "id=\"wix-warmup-data\"";
    private const int MaxDescription = 1500;

    /// <param name="NotLoaded">Events the site has but left out of the page's data ("load more"), so the bot can't see them.</param>
    public sealed record Result(List<FoundEvent> Events, int NotLoaded);

    /// <summary>The events in the page's Wix data, past ones included; none when it isn't such a page.</summary>
    public static Result Parse(string html, Uri baseUri)
    {
        var found = new List<FoundEvent>();
        if (ReadData(html)?["appsWarmupData"]?["dataBinding"]?["dataStore"] is not JsonObject store
            || store["recordsByCollectionId"] is not JsonObject collections) return new Result(found, 0);

        foreach (var (_, records) in collections)
        {
            if (records is not JsonObject byId) continue;
            foreach (var (id, record) in byId)
            {
                if (record is JsonObject fields && ToEvent(id, fields, baseUri) is { } e) found.Add(e);
            }
        }

        var notLoaded = 0;
        if (found.Count > 0 && store["recordInfosByDatasetId"] is JsonObject datasets)
        {
            foreach (var (_, dataset) in datasets)
            {
                var size = (dataset as JsonObject)?["datasetSize"] as JsonObject;
                if (Int(size?["total"]) is { } total && Int(size?["loaded"]) is { } loaded) notLoaded = Math.Max(notLoaded, total - loaded);
            }
        }
        return new Result(found.OrderBy(e => e.Start).ToList(), notLoaded);
    }

    /// <summary>
    /// The part of a link that names the event (its date and record number). It stays the same when the venue gives the
    /// event a page of its own later, or when its list is read from another page of the site.
    /// </summary>
    public static string EventKey(string link)
    {
        var hash = link.LastIndexOf('#');
        return hash < 0 ? string.Empty : link[(hash + 1)..];
    }

    private static JsonNode? ReadData(string html)
    {
        var marker = html.IndexOf(DataMarker, StringComparison.Ordinal);
        var start = marker < 0 ? -1 : html.IndexOf('>', marker);
        var end = start < 0 ? -1 : html.IndexOf("</script>", start, StringComparison.OrdinalIgnoreCase);
        if (end < 0) return null;
        try
        {
            return JsonNode.Parse(html[(start + 1)..end]);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static FoundEvent? ToEvent(string id, JsonObject fields, Uri baseUri)
    {
        var title = Spaces().Replace(Str(fields["title"]) ?? string.Empty, " ").Trim();
        if (title.Length == 0
            || !DateOnly.TryParseExact(Str(fields["date"]), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
            || Bool(fields["active"]) == false
            || (Str(fields["_publishStatus"]) ?? "PUBLISHED") != "PUBLISHED") return null;

        var startTime = ToTime(Str(fields["startTime"]));
        var start = day.ToDateTime(startTime ?? new TimeOnly(21, 0));
        DateTime? end = null;
        if (startTime is not null && ToTime(Str(fields["endTime"])) is { } endTime && endTime != startTime)
        {
            end = day.ToDateTime(endTime);
            if (end < start) end = end.Value.AddDays(1); // "8 PM to 2 AM" ends the next morning
        }

        // Nights share a page (every Fetish Night has /fetishnight) or have none, so the date and the record's number are
        // added: the link then belongs to this event alone, and still opens the page.
        var page = Str(fields["eventPageUrl"])?.Trim();
        var link = EventLimits.IsWebUrl(page ?? string.Empty) ? page! : baseUri.GetLeftPart(UriPartial.Path);
        link = $"{link.Split('#')[0]}#{day:yyyy-MM-dd}-{id[..Math.Min(8, id.Length)]}";

        return new FoundEvent(
            Title: title,
            Venue: string.Empty,
            Start: DateTime.SpecifyKind(start, DateTimeKind.Unspecified),
            End: end is null ? null : DateTime.SpecifyKind(end.Value, DateTimeKind.Unspecified),
            TimeStated: startTime is not null,
            Category: string.Empty,
            Description: DescriptionOf(fields),
            ImageNumber: 0,
            Confidence: "high",
            Notes: startTime is null ? "Time not stated (9 PM used)." : "Read from the site's event data.",
            ImageUrl: ImageAddress(Str(fields["image"])),
            Link: link);
    }

    // "DJ HEX-A-GONE · $5 cover", then the longer of the site's two descriptions (the long one has dress codes and the like).
    private static string DescriptionOf(JsonObject fields)
    {
        var host = Spaces().Replace(Str(fields["dj"]) ?? string.Empty, " ").Trim();
        var cover = (Str(fields["cover"]) ?? string.Empty).Trim();
        cover = cover.Length == 0 ? "" : cover.Equals("no", StringComparison.OrdinalIgnoreCase) ? "No cover" : $"{cover} cover";
        var first = string.Join(" · ", new[] { host, cover }.Where(s => s.Length > 0));

        var texts = new[] { Str(fields["description"]), Str(fields["longDiscription"]), Str(fields["longDescription"]) };
        var body = texts.Select(Tidy).MaxBy(t => t.Length) ?? string.Empty;
        var text = string.Join("\n\n", new[] { first, body }.Where(s => s.Length > 0));
        if (text.Length <= MaxDescription) return text;
        var cut = text.LastIndexOf(' ', MaxDescription);
        return text[..(cut > 200 ? cut : MaxDescription)].TrimEnd(',', ';', ':', ' ') + "…";
    }

    // Single spaces, at most one blank line, no zero-width characters (Wix's editor leaves them).
    private static string Tidy(string? text)
    {
        var lines = ZeroWidth().Replace(text ?? string.Empty, "").Replace("\r", "").Split('\n').Select(l => Spaces().Replace(l, " ").Trim());
        return BlankLines().Replace(string.Join('\n', lines), "\n\n").Trim();
    }

    private static TimeOnly? ToTime(string? value) =>
        TimeOnly.TryParseExact(value, ["HH:mm:ss.fff", "HH:mm:ss", "HH:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
            ? time
            : null;

    // "wix:image://v1/244d19_….webp/Name.webp#originWidth=853…" → the picture on Wix's image server.
    private static string ImageAddress(string? image)
    {
        var file = WixImage().Match(image ?? string.Empty);
        return file.Success ? $"https://static.wixstatic.com/media/{file.Groups["file"].Value}" : string.Empty;
    }

    [GeneratedRegex(@"^wix:image://v1/(?<file>[A-Za-z0-9_~.\-]+)(?:/|#|$)")]
    private static partial Regex WixImage();

    [GeneratedRegex(@"[\u200B-\u200D\uFEFF]")]
    private static partial Regex ZeroWidth();

    [GeneratedRegex(@"[ \t\u00A0]+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex BlankLines();
}
