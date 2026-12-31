using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Events.Api.Services.Bot;

// Reads Seattle Area Punk Shows (https://seattleareapunkshows.org/): a wall of flyers with no text, where each flyer's
// file name says the date and usually the venue or the bands:
//   <img src="images/12.31.26 At The Kraken.jpg">, "01.23.27 In Seattle.jpg", "01.08.27 Holz, Noceur, Hvlk Hands.jpg"
// The page also loads web/venues.js, the site's own data: its venues by city (SAPS_VENUES), the venue of flyers named
// after bands (SAPS_FOLDER_VENUE) and ticket links (SAPS_TICKETS). Only shows in the wanted city are kept.
// Start times are only on the flyers, so every show gets the 9 PM placeholder.
public static partial class FlyerWallEvents
{
    /// <summary>What the wall lists.</summary>
    /// <param name="Listed">Every dated flyer, wherever the show is.</param>
    /// <param name="Elsewhere">Shows in other cities, left out.</param>
    /// <param name="Unplaced">Flyers whose city can't be told, left out.</param>
    public record Result(List<FoundEvent> Events, int Listed, int Elsewhere, List<string> Unplaced);

    private sealed record Venue(string Name, string City);

    /// <summary>The address of the site's venue data when the page is such a flyer wall, else null.</summary>
    public static string? FindVenueData(string html, Uri baseUri)
    {
        var script = VenueScript().Match(html);
        if (!script.Success || FlyerImage().Matches(html).Count < 3) return null;
        return Uri.TryCreate(baseUri, WebUtility.HtmlDecode(script.Groups["src"].Value), out var uri) && uri.Host == baseUri.Host
            ? uri.AbsoluteUri
            : null;
    }

    /// <summary>The shows in <paramref name="city"/>, or null when the venue data can't be read.</summary>
    public static Result? Parse(string html, string venueData, Uri baseUri, string city)
    {
        var venues = ReadVenues(venueData);
        if (venues.Count == 0) return null;
        var cities = venues.Values.Select(v => Key(v.City)).ToHashSet();
        var venueByFile = ReadMap(venueData, "SAPS_FOLDER_VENUE");
        var tickets = ReadMap(venueData, "SAPS_TICKETS");

        var events = new List<FoundEvent>();
        var unplaced = new List<string>();
        var seen = new HashSet<string>();
        int listed = 0, elsewhere = 0;

        foreach (Match m in FlyerImage().Matches(html))
        {
            var src = WebUtility.HtmlDecode(m.Groups["src"].Value);
            var slash = src.LastIndexOf('/');
            var file = Uri.UnescapeDataString(src[(slash + 1)..]);
            if (!seen.Add(file)) continue;

            var name = FileName().Match(file);
            if (!name.Success || ReadDate(name) is not { } date) continue;
            listed++;

            // "at Chop Suey", "Great Falls, Lana Del Rabies at Black Lodge", "In Seattle", or only the bands.
            var text = CopyNumber().Replace(Spaces().Replace(name.Groups["text"].Value.Replace(';', ' '), " ").Trim(), "").Trim();
            Venue? venue = null;
            var bands = string.Empty;
            var inCity = false;
            if (AtVenue().Match(text) is { Success: true } at && venues.TryGetValue(Key(at.Groups["venue"].Value), out var named))
            {
                (venue, bands) = (named, at.Groups["bands"].Value);
            }
            else if (InTown().Match(text) is { Success: true } town && cities.Contains(Key(town.Groups["town"].Value)))
            {
                inCity = Key(town.Groups["town"].Value) == Key(city);
                bands = town.Groups["bands"].Value;
                if (!inCity)
                {
                    elsewhere++;
                    continue;
                }
            }
            else if (venueByFile.TryGetValue(file, out var listedVenue) && venues.TryGetValue(Key(listedVenue), out var known))
            {
                (venue, bands) = (known, text);
            }

            if (venue is null && !inCity)
            {
                unplaced.Add(file);
                continue;
            }
            if (venue is not null && Key(venue.City) != Key(city))
            {
                elsewhere++;
                continue;
            }

            bands = bands.Trim(' ', ',');
            // "Show at …", not "Punk show at …": titles sharing two words on one day would look like the same event.
            var title = bands.Length > 0 ? bands : venue is null ? $"Show in {city}" : $"Show at {venue.Name}";
            var link = tickets.TryGetValue(file, out var ticket) && Events.Api.Data.EventLimits.IsWebUrl(ticket) ? ticket : string.Empty;
            var image = Uri.TryCreate(baseUri, src[..(slash + 1)] + Uri.EscapeDataString(file), out var imageUri) ? imageUri.AbsoluteUri : string.Empty;

            events.Add(new FoundEvent(
                Title: title,
                Venue: venue?.Name ?? string.Empty,
                Start: DateTime.SpecifyKind(date.ToDateTime(new TimeOnly(21, 0)), DateTimeKind.Unspecified),
                End: null,
                TimeStated: false,
                Category: string.Empty,
                Description: string.Empty,
                ImageNumber: 0,
                Confidence: "medium",
                Notes: "Time not stated (9 PM used): check the flyer for the time" + (bands.Length > 0 ? "." : " and the bands.") +
                       (venue is null ? " The venue isn't listed either." : ""),
                ImageUrl: image,
                Link: link));
        }
        return new Result(events, listed, elsewhere, unplaced);
    }

    private static DateOnly? ReadDate(Match name)
    {
        var month = int.Parse(name.Groups["m"].Value, CultureInfo.InvariantCulture);
        var day = int.Parse(name.Groups["d"].Value, CultureInfo.InvariantCulture);
        var year = int.Parse(name.Groups["y"].Value, CultureInfo.InvariantCulture);
        if (year < 100) year += 2000;
        return year is >= 2000 and <= 2100 && month is >= 1 and <= 12 && day >= 1 && day <= DateTime.DaysInMonth(year, month)
            ? new DateOnly(year, month, day)
            : null;
    }

    // Venue names as the site matches them: no "the", only letters and digits ("Add A Ball" = "AddABall").
    private static string Key(string name)
    {
        var s = name.Trim().ToLowerInvariant();
        if (s.StartsWith("the ", StringComparison.Ordinal)) s = s[4..];
        return NotAlphanumeric().Replace(s, "");
    }

    private static Dictionary<string, Venue> ReadVenues(string js)
    {
        var result = new Dictionary<string, Venue>();
        if (ReadAssigned(js, "SAPS_VENUES") is not { ValueKind: JsonValueKind.Object } root
            || !root.TryGetProperty("cities", out var cities) || cities.ValueKind != JsonValueKind.Array) return result;

        foreach (var c in cities.EnumerateArray())
        {
            if (Text(c, "city") is not { Length: > 0 } city || !c.TryGetProperty("venues", out var list)
                || list.ValueKind != JsonValueKind.Array) continue;
            foreach (var v in list.EnumerateArray())
            {
                if (Text(v, "name") is not { Length: > 0 } name) continue;
                var venue = new Venue(name.Trim(), city.Trim());
                result[Key(name)] = venue;
                if (!v.TryGetProperty("aliases", out var aliases) || aliases.ValueKind != JsonValueKind.Array) continue;
                foreach (var alias in aliases.EnumerateArray())
                {
                    if (alias.ValueKind == JsonValueKind.String) result[Key(alias.GetString()!)] = venue;
                }
            }
        }
        return result;
    }

    // An object of texts, like { "01.02.27 at Chop Suey.jpg": "https://…" }.
    private static Dictionary<string, string> ReadMap(string js, string variable)
    {
        var result = new Dictionary<string, string>();
        if (ReadAssigned(js, variable) is not { ValueKind: JsonValueKind.Object } root) return result;
        foreach (var p in root.EnumerateObject())
        {
            if (p.Value.ValueKind == JsonValueKind.String) result[p.Name] = p.Value.GetString()!;
        }
        return result;
    }

    private static string? Text(JsonElement e, string property) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(property, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    // The JSON value in "window.NAME = {…};" (the script holds several).
    private static JsonElement? ReadAssigned(string js, string variable)
    {
        var at = js.IndexOf($"window.{variable} ", StringComparison.Ordinal);
        if (at < 0) at = js.IndexOf($"window.{variable}=", StringComparison.Ordinal);
        if (at < 0) return null;
        var start = js.IndexOf('{', at);
        if (start < 0) return null;
        try
        {
            var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(js[start..]));
            using var doc = JsonDocument.ParseValue(ref reader);
            return doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    [GeneratedRegex(@"<script\b[^>]*\bsrc=""(?<src>[^""]*\bvenues\.js(?:\?[^""]*)?)""", RegexOptions.IgnoreCase)]
    private static partial Regex VenueScript();

    [GeneratedRegex(@"<img\b[^>]*\bsrc=""(?<src>[^""]*?\d{1,2}[.\-]\d{1,2}[.\-]\d{2,4}[^""/]*\.(?:jpe?g|png|gif|webp))""", RegexOptions.IgnoreCase)]
    private static partial Regex FlyerImage();

    [GeneratedRegex(@"^(?<m>\d{1,2})[.\-](?<d>\d{1,2})[.\-](?<y>\d{4}|\d{2})(?!\d)(?<text>.*?)(?:\.(?:jpe?g|png|gif|webp))+$", RegexOptions.IgnoreCase)]
    private static partial Regex FileName();

    // The last " at " before a name without commas.
    [GeneratedRegex(@"^(?:(?<bands>.*)\s)?(?:at|@)\s+(?<venue>[^,]+)$", RegexOptions.IgnoreCase)]
    private static partial Regex AtVenue();

    [GeneratedRegex(@"^(?:(?<bands>.*)\s)?in\s+(?<town>[^,]+?)(?:,?\s+WA)?$", RegexOptions.IgnoreCase)]
    private static partial Regex InTown();

    // "At Central Saloon (1)": the site's number for a second file with the same name.
    [GeneratedRegex(@"\s*\(\d+\)$")]
    private static partial Regex CopyNumber();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"[^a-z0-9]")]
    private static partial Regex NotAlphanumeric();
}
