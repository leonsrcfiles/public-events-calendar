using System.Text.RegularExpressions;
using Events.Api.Data;
using Events.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Events.Api.Services.Bot;

/// <summary>An event already on the calendar or already suggested, to avoid duplicates.</summary>
/// <param name="Link">The event's own page on a venue's events list (Squarespace), or empty.</param>
public sealed partial record KnownEvent(string Title, DateTime Start, string Location, string Link)
{
    public bool LooksLike(string title, DateTime start, string location, string link)
    {
        // Both from a venue's events list: each event there has its own page, so the link decides.
        if (Link.Length > 0 && link.Length > 0) return Link == link;
        if (Start.Date != start.Date) return false;

        // Similar title on the same day (from any location, since a promoter and a venue may both post it).
        if (SimilarTitles(Title, title)) return true;

        // Same location at the same time, but only when neither came from a venue's list: venues with several
        // rooms (Kremwerk, Timbre Room, Cherry) list different events starting at the same time.
        return Link.Length == 0 && link.Length == 0 && Start == start && EventLimits.SameLocation(Location, location);
    }

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex Word();

    private static readonly HashSet<string> SmallWords =
        ["the", "a", "an", "at", "and", "of", "with", "w", "presents", "present", "night", "party", "feat", "ft"];

    private static string[] Words(string title) =>
        Word().Matches(title.ToLowerInvariant()).Select(m => m.Value).Where(w => !SmallWords.Contains(w)).ToArray();

    public static bool SimilarTitles(string a, string b)
    {
        var wa = Words(a);
        var wb = Words(b);
        if (wa.Length == 0 || wb.Length == 0) return false;

        var ja = string.Join(' ', wa);
        var jb = string.Join(' ', wb);
        if (ja == jb) return true;
        if ((ja.Length >= 5 && jb.Contains(ja)) || (jb.Length >= 5 && ja.Contains(jb))) return true;

        var sa = wa.ToHashSet();
        var sb = wb.ToHashSet();
        return sa.Intersect(sb).Count() / (double)sa.Union(sb).Count() >= 0.5;
    }
}

/// <summary>What happened to the events Claude found in one page or pasted post.</summary>
public record AddResult(List<EventSuggestion> Added, int Duplicates, int OutOfRange);

// Turns events Claude found into pending suggestions: skips past/far-off events and duplicates, picks the
// location and category, saves flyers. Used by the daily/manual check and by "Paste a post".
// It only adds to the DbContext: the caller saves.
public class SuggestionBuilder
{
    /// <summary>SourceKey of suggestions read from a venue's events list, where SourceUrl is the event's own page.</summary>
    public const string ListedSourceKey = "squarespace";

    private readonly EventsDbContext db;
    private readonly EventImages images;
    private readonly List<KnownEvent> known;
    private readonly int maxDaysAhead;

    private SuggestionBuilder(EventsDbContext db, EventImages images, List<string> categories, List<Location> locations,
        List<KnownEvent> known, DateOnly today, int maxDaysAhead)
    {
        this.db = db;
        this.images = images;
        Categories = categories;
        Locations = locations;
        this.known = known;
        Today = today;
        this.maxDaysAhead = maxDaysAhead;
    }

    public List<string> Categories { get; }
    public List<Location> Locations { get; }
    public DateOnly Today { get; }

    /// <param name="includeDismissed">Treat dismissed suggestions as known too (the bot does; a deliberate paste doesn't).</param>
    public static async Task<SuggestionBuilder> CreateAsync(
        EventsDbContext db, EventImages images, int maxDaysAhead, bool includeDismissed, CancellationToken ct)
    {
        var today = Seattle.Today;
        var from = today.AddDays(-1).ToDateTime(TimeOnly.MinValue);

        var events = await db.Events.AsNoTracking().Where(e => e.Start >= from)
            .Select(e => new { e.Title, e.Start, e.Location, Link = "" }).ToListAsync(ct);
        // Only suggestions from a venue's events list carry the event's own page; for others SourceUrl is the
        // whole events page (or empty), which says nothing about which event it was.
        var suggestions = await db.EventSuggestions.AsNoTracking()
            .Where(s => s.Start >= from && (s.Status == SuggestionStatus.Pending || s.Status == SuggestionStatus.Approved
                                            || (includeDismissed && s.Status == SuggestionStatus.Dismissed)))
            .Select(s => new { s.Title, s.Start, s.Location, Link = s.SourceKey == ListedSourceKey ? s.SourceUrl : "" })
            .ToListAsync(ct);

        return new SuggestionBuilder(
            db,
            images,
            await db.Categories.AsNoTracking().OrderBy(c => c.SortOrder).Select(c => c.Name).ToListAsync(ct),
            await db.Locations.AsNoTracking().OrderBy(l => l.Name).ToListAsync(ct),
            events.Concat(suggestions).Select(x => new KnownEvent(x.Title, x.Start, x.Location, x.Link)).ToList(),
            today,
            maxDaysAhead);
    }

    /// <param name="location">Where the events came from, or null to work it out from each event's venue.</param>
    /// <param name="download">Fetches an event's ImageUrl (only called for events that are actually added).</param>
    public async Task<AddResult> AddAsync(
        IReadOnlyList<FoundEvent> events, IReadOnlyList<PostImage> postImages, Location? location,
        string sourceUrl, string sourceKey, CancellationToken ct,
        Func<string, CancellationToken, Task<byte[]?>>? download = null)
    {
        var added = new List<EventSuggestion>();
        int duplicates = 0, outOfRange = 0;
        var savedImages = new Dictionary<int, string>();
        var downloaded = new Dictionary<string, string>();

        foreach (var f in events)
        {
            var date = DateOnly.FromDateTime(f.Start);
            if (date < Today || date > Today.AddDays(maxDaysAhead))
            {
                outOfRange++;
                continue;
            }

            var (locationId, locationName) = PickLocation(location, f.Venue);
            if (known.Any(k => k.LooksLike(f.Title, f.Start, locationName, f.Link)))
            {
                duplicates++;
                continue;
            }

            var category = EventLimits.NormalizeCategory(f.Category);
            if (!Categories.Contains(category)) category = string.Empty;

            var image = string.Empty;
            if (f.ImageNumber >= 1 && f.ImageNumber <= postImages.Count)
            {
                if (!savedImages.TryGetValue(f.ImageNumber, out var name))
                {
                    name = await images.SaveAsync(postImages[f.ImageNumber - 1].Bytes, ct) ?? string.Empty;
                    savedImages[f.ImageNumber] = name;
                }
                image = name;
            }
            else if (f.ImageUrl.Length > 0 && download is not null)
            {
                if (!downloaded.TryGetValue(f.ImageUrl, out var name))
                {
                    var bytes = await download(f.ImageUrl, ct);
                    name = bytes is null ? string.Empty : await images.SaveAsync(bytes, ct) ?? string.Empty;
                    downloaded[f.ImageUrl] = name;
                }
                image = name;
            }

            var notes = f.Notes;
            if (!f.TimeStated && !notes.Contains("time", StringComparison.OrdinalIgnoreCase))
            {
                notes = string.Join(' ', new[] { "Time not stated.", notes }.Where(n => n.Length > 0));
            }

            var suggestion = new EventSuggestion
            {
                Id = Guid.NewGuid(),
                LocationId = locationId,
                Location = Cut(locationName, EventLimits.LocationMax),
                Title = Cut(f.Title, EventLimits.TitleMax),
                Description = Cut(f.Description, EventLimits.DescriptionMax),
                Category = category,
                Image = image,
                Start = f.Start,
                End = f.End,
                SourceUrl = Cut(f.Link.Length > 0 ? f.Link : sourceUrl, EventLimits.UrlMax),
                SourceKey = Cut(sourceKey, 200),
                Confidence = Cut(f.Confidence, 20),
                Notes = Cut(notes, 1000),
                Status = SuggestionStatus.Pending,
                CreatedUtc = DateTime.UtcNow,
            };
            db.EventSuggestions.Add(suggestion);
            known.Add(new KnownEvent(suggestion.Title, suggestion.Start, suggestion.Location, f.Link));
            added.Add(suggestion);
        }

        return new AddResult(added, duplicates, outOfRange);
    }

    // The given location; otherwise the listed location matching the venue Claude read; otherwise the venue as written.
    private (int? Id, string Name) PickLocation(Location? location, string venue)
    {
        if (location is not null) return (location.Id, location.Name);
        if (string.IsNullOrWhiteSpace(venue)) return (null, string.Empty);

        var match = Locations.FirstOrDefault(l => EventLimits.SameLocation(l.Name, venue))
                    ?? Locations.FirstOrDefault(l => Contains(venue, l.Name) || Contains(l.Name, venue));
        return match is not null ? (match.Id, match.Name) : (null, EventLimits.NormalizeLocation(venue));
    }

    // "The Cuff Complex" contains "THE CUFF"; very short names don't count.
    private static bool Contains(string text, string part) =>
        part.Trim().Length >= 4 && text.Contains(part.Trim(), StringComparison.OrdinalIgnoreCase);

    private static string Cut(string value, int max) => value.Length <= max ? value : value[..max];
}
