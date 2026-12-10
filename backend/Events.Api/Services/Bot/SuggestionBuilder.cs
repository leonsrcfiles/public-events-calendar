using System.Text.RegularExpressions;
using Events.Api.Data;
using Events.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Events.Api.Services.Bot;

/// <summary>An event already on the calendar or already suggested, to avoid duplicates.</summary>
/// <param name="Link">The event's own page on a venue's events list (Squarespace), or empty.</param>
/// <param name="NeedsLink">
/// A one-off calendar event with no link yet that this stands for (the event itself, or the suggestion it was added
/// from), so a check that finds it again can give it the link it found.
/// </param>
public sealed partial record KnownEvent(string Title, DateTime Start, string Location, string Link, Guid? NeedsLink = null)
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
/// <param name="Merged">Dates folded into a repeating suggestion (see RepeatFinder), beyond its first date.</param>
/// <param name="LinksAdded">Calendar events that had no link and got the one found for them.</param>
public record AddResult(List<EventSuggestion> Added, int Duplicates, int OutOfRange, int Merged = 0, int LinksAdded = 0);

// Turns events Claude found into pending suggestions: skips past/far-off events and duplicates, picks the
// location and category, saves flyers. Used by the daily/manual check and by "Paste a post".
// It only adds to the DbContext: the caller saves.
public class SuggestionBuilder
{
    /// <summary>SourceKey of suggestions read from a venue's events list, where SourceUrl is the event's own page.</summary>
    public const string ListedSourceKey = "squarespace";

    /// <summary>
    /// SourceKey of a repeating suggestion made from several dates of a venue's list. Its SourceUrl is only the first
    /// date's page, so it must not be used to spot duplicates (its dates are matched by title instead).
    /// </summary>
    public const string ListedRepeatSourceKey = "squarespace-repeat";

    /// <summary>SourceKey of repeating suggestions read from a page of regular nights (RegularNights, e.g. Pony's).</summary>
    public const string RegularNightsSourceKey = "regular-nights";

    /// <summary>SourceKey of suggestions read from Partiful event pages (PartifulEvents), where SourceUrl is the event's page.</summary>
    public const string PartifulSourceKey = "partiful";

    /// <summary>SourceKey of suggestions read from a page's schema.org event data (StructuredEvents, e.g. Massive's).</summary>
    public const string StructuredSourceKey = "schema-event";

    /// <summary>
    /// Sources whose SourceUrl is the event's own page (or ticket page), so the link alone tells events apart.
    /// An event from such a source that had no link of its own is saved with "-nolink" added to the key instead,
    /// since its SourceUrl is then the whole events page, shared with other events.
    /// </summary>
    private static bool HasOwnPage(string sourceKey) => sourceKey is ListedSourceKey or PartifulSourceKey or StructuredSourceKey;

    /// <summary>The suggested event's own page, to fill in the event form's link, or empty when there isn't one.</summary>
    public static string EventLinkOf(EventSuggestion s) =>
        HasOwnPage(s.SourceKey) && EventLimits.IsWebUrl(s.SourceUrl) ? s.SourceUrl : string.Empty;

    private const string NoLinkSuffix = "-nolink";

    private readonly EventsDbContext db;
    private readonly EventImages images;
    private readonly List<KnownEvent> known;
    private readonly int maxDaysAhead;

    private readonly KeywordMatcher keywords;

    private SuggestionBuilder(EventsDbContext db, EventImages images, List<Category> categories, List<Location> locations,
        List<KnownEvent> known, DateOnly today, int maxDaysAhead)
    {
        this.db = db;
        this.images = images;
        Categories = categories.Select(c => c.Name).ToList();
        keywords = new KeywordMatcher(categories.Select(c => (c.Name, c.Keywords)));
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

        // Repeating events and suggestions count once for each of their dates.
        // One-off events without a link can get one from a later check (NeedsLink); a repeating event doesn't, since a
        // venue's link is for one date. Calendar events' own links aren't used to spot duplicates (an admin may have
        // typed any page), only suggestions' links are.
        var eventRows = await db.Events.AsNoTracking().Where(e => e.Start >= from || e.Recurrence != "")
            .Select(e => new { e.Id, e.Title, e.Start, e.End, e.Location, e.Recurrence, e.Link }).ToListAsync(ct);
        var needLink = eventRows.Where(e => e.Recurrence == "" && e.Link == "").Select(e => e.Id).ToHashSet();
        var events = eventRows.Select(e => new
        {
            e.Title, e.Start, e.End, e.Location, e.Recurrence, Link = "",
            NeedsLink = needLink.Contains(e.Id) ? e.Id : (Guid?)null,
        });
        // Only suggestions from a venue's events list carry the event's own page; for others SourceUrl is the
        // whole events page (or empty), which says nothing about which event it was.
        // An approved suggestion stops counting once its event is deleted from the calendar, so it can be found again.
        var suggestions = await db.EventSuggestions.AsNoTracking()
            .Where(s => (s.Start >= from || s.Recurrence != "")
                        && (s.Status == SuggestionStatus.Pending
                            || (s.Status == SuggestionStatus.Approved && (s.EventId == null || db.Events.Any(e => e.Id == s.EventId)))
                            || (includeDismissed && s.Status == SuggestionStatus.Dismissed)))
            .Select(s => new
            {
                s.Title, s.Start, s.End, s.Location, s.Recurrence,
                Link = s.SourceKey == ListedSourceKey || s.SourceKey == PartifulSourceKey || s.SourceKey == StructuredSourceKey ? s.SourceUrl : "",
                s.Status, s.EventId,
            })
            .ToListAsync(ct);

        // Skipped dates of a repeating event count as known too, so the bot doesn't bring back a date the admin took out.
        var known = new List<KnownEvent>();
        var all = events.Concat(suggestions.Select(s => new
        {
            s.Title, s.Start, s.End, s.Location, s.Recurrence, s.Link,
            NeedsLink = s.Status == SuggestionStatus.Approved && s.EventId is { } id && needLink.Contains(id) ? s.EventId : null,
        }));
        foreach (var x in all)
        {
            foreach (var (start, _) in Series.Occurrences(x.Start, x.End, x.Recurrence, string.Empty,
                         today.AddDays(-1), today.AddDays(maxDaysAhead + 7)))
            {
                known.Add(new KnownEvent(x.Title, start, x.Location, x.Link, x.NeedsLink));
            }
        }

        return new SuggestionBuilder(
            db,
            images,
            await db.Categories.AsNoTracking().OrderBy(c => c.SortOrder).ThenBy(c => c.Name).ToListAsync(ct),
            await db.Locations.AsNoTracking().OrderBy(l => l.Name).ToListAsync(ct),
            known,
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
        int duplicates = 0, outOfRange = 0, linksAdded = 0;
        var savedImages = new Dictionary<int, string>();
        var downloaded = new Dictionary<string, string>();
        var lastDay = Today.AddDays(maxDaysAhead);

        // First skip past and far-off dates, and events already on the calendar or already suggested.
        var fresh = new List<Candidate>();
        foreach (var found in events)
        {
            var f = found;
            if (f.Recurrence.Length > 0)
            {
                // A repeating event is suggested from its next date on.
                var (start, end, rule) = (f.Start, f.End, f.Recurrence);
                f = Series.TryMoveTo(Today, ref start, ref end, ref rule)
                    ? f with { Start = start, End = end, Recurrence = rule }
                    : f with { Recurrence = string.Empty };
            }

            // An end more than a day later is usually a typo on the site (The Cuff listed a Friday night as ending
            // the next Saturday): leave it off rather than fill a week of the calendar.
            if (f.End is { } longEnd && longEnd - f.Start > TimeSpan.FromHours(24))
            {
                var said = longEnd.ToString("ddd MMM d, h:mm tt", System.Globalization.CultureInfo.GetCultureInfo("en-US"));
                f = f with
                {
                    End = null,
                    Notes = string.Join(' ', new[] { f.Notes, $"The site says it ends {said}, more than a day after it starts, so the end was left off. Set it in the form if that's right." }.Where(n => n.Length > 0)),
                };
            }

            var date = DateOnly.FromDateTime(f.Start);
            if (date < Today || date > lastDay)
            {
                outOfRange++;
                continue;
            }

            var (locationId, locationName) = PickLocation(location, f.Venue);
            if (IsKnown(f, locationName, lastDay))
            {
                duplicates++;
                if (await AddLinkAsync(f, locationName, sourceUrl, ct)) linksAdded++;
                continue;
            }
            fresh.Add(new Candidate(f, locationId, locationName));
        }

        // An event listed on several dates in a steady pattern becomes one repeating suggestion.
        var candidates = RepeatFinder.Combine(fresh, out var merged);

        foreach (var c in candidates)
        {
            var f = c.Event;
            var (locationId, locationName) = (c.LocationId, c.LocationName);

            // Category keywords decide. Events hold one category, so the first match (in filter-bar order) wins.
            // With no keyword match, keep the category Claude picked (pasted posts, non-Squarespace pages), if listed.
            var matches = keywords.Match(f.Title, f.Description);
            var category = matches.Count > 0 ? matches[0] : EventLimits.NormalizeCategory(f.Category);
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
            if (matches.Count > 1)
            {
                notes = string.Join(' ', new[] { notes, $"Keywords also match: {string.Join(", ", matches.Skip(1))}." }.Where(n => n.Length > 0));
            }
            if (!f.TimeStated && !notes.Contains("time", StringComparison.OrdinalIgnoreCase))
            {
                notes = string.Join(' ', new[] { "Time not stated.", notes }.Where(n => n.Length > 0));
            }

            var link = c.Combined ? c.PageLink : f.Link;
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
                Recurrence = f.Recurrence,
                SourceUrl = Cut(link.Length > 0 ? link : sourceUrl, EventLimits.UrlMax),
                SourceKey = Cut(
                    !HasOwnPage(sourceKey) ? sourceKey
                    : c.Combined ? ListedRepeatSourceKey
                    : link.Length == 0 ? sourceKey + NoLinkSuffix
                    : sourceKey, 200),
                Confidence = Cut(f.Confidence, 20),
                Notes = Cut(notes, 1000),
                Status = SuggestionStatus.Pending,
                CreatedUtc = DateTime.UtcNow,
            };
            db.EventSuggestions.Add(suggestion);
            foreach (var (start, _) in Series.Occurrences(f.Start, f.End, f.Recurrence, string.Empty, Today, lastDay.AddDays(7)))
            {
                known.Add(new KnownEvent(suggestion.Title, start, suggestion.Location, f.Link));
            }
            added.Add(suggestion);
        }

        return new AddResult(added, duplicates, outOfRange, merged, linksAdded);
    }

    // A found event that's already on the calendar: if it's a one-off event with no link yet, give it the event's own
    // page that was found (not the shared events page). The caller saves.
    private async Task<bool> AddLinkAsync(FoundEvent f, string locationName, string sourceUrl, CancellationToken ct)
    {
        var link = f.Link.Trim();
        if (f.Recurrence.Length > 0 || link.Length == 0 || link == sourceUrl || link.Length > EventLimits.UrlMax
            || !EventLimits.IsWebUrl(link)) return false;

        var matches = known.Where(k => k.NeedsLink is not null && k.LooksLike(f.Title, f.Start, locationName, link)).ToList();
        // The suggestion it was added from has the same link: sure. Otherwise only when one event matches by title/time.
        var id = matches.FirstOrDefault(k => k.Link == link)?.NeedsLink;
        if (id is null)
        {
            var ids = matches.Select(k => k.NeedsLink).Distinct().ToList();
            if (ids.Count != 1) return false;
            id = ids[0];
            // It was added from a different page (another event on the same day with a similar title): leave it.
            if (known.Any(k => k.NeedsLink == id && k.Link.Length > 0 && k.Link != link)) return false;
        }

        if (id is not { } eventId) return false;
        var e = await db.Events.FindAsync([eventId], ct);
        if (e is null || e.Link.Length > 0 || e.Recurrence.Length > 0) return false;
        e.Link = link;
        e.UpdatedUtc = DateTime.UtcNow;
        // Each event gets one link, so another found event can't claim it too.
        for (var i = 0; i < known.Count; i++)
        {
            if (known[i].NeedsLink == id) known[i] = known[i] with { NeedsLink = null };
        }
        return true;
    }

    // Already on the calendar or suggested. A repeating event counts as known when its next few dates all are.
    private bool IsKnown(FoundEvent f, string locationName, DateOnly lastDay)
    {
        if (f.Recurrence.Length == 0) return known.Any(k => k.LooksLike(f.Title, f.Start, locationName, f.Link));

        var dates = Series.Occurrences(f.Start, f.End, f.Recurrence, string.Empty, Today, lastDay).Take(3).ToList();
        return dates.Count > 0 && dates.All(d => known.Any(k => k.LooksLike(f.Title, d.Start, locationName, string.Empty)));
    }

    /// <summary>
    /// Gives waiting suggestions that have no category one from the category keywords, so keywords added after a
    /// check still apply. Returns how many changed; the caller saves.
    /// </summary>
    public static async Task<int> ApplyKeywordsToPendingAsync(EventsDbContext db, CancellationToken ct)
    {
        var categories = await db.Categories.AsNoTracking().OrderBy(c => c.SortOrder).ThenBy(c => c.Name).ToListAsync(ct);
        var matcher = new KeywordMatcher(categories.Select(c => (c.Name, c.Keywords)));
        var changed = 0;
        foreach (var s in await db.EventSuggestions.Where(s => s.Status == SuggestionStatus.Pending && s.Category == "").ToListAsync(ct))
        {
            var matches = matcher.Match(s.Title, s.Description);
            if (matches.Count == 0) continue;
            s.Category = matches[0];
            changed++;
        }
        return changed;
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
