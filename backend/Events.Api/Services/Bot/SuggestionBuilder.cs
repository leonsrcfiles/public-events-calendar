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
/// <param name="EventId">The calendar event it stands for (itself, or the event an approved suggestion became), or null.</param>
/// <param name="PendingSuggestionId">The waiting suggestion it stands for, or null.</param>
public sealed partial record KnownEvent(
    string Title, DateTime Start, string Location, string Link, Guid? NeedsLink = null,
    Guid? EventId = null, Guid? PendingSuggestionId = null)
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

    // "SP 101: Intro to…": the code a class's title starts with.
    [GeneratedRegex(@"^\s*(?<subject>[A-Z]{2,4})\s?(?<number>\d{3})\b", RegexOptions.IgnoreCase)]
    private static partial Regex ClassCode();

    private static readonly HashSet<string> SmallWords =
        ["the", "a", "an", "at", "and", "of", "with", "w", "presents", "present", "night", "party", "feat", "ft"];

    private static string[] Words(string title) =>
        Word().Matches(title.ToLowerInvariant()).Select(m => m.Value).Where(w => !SmallWords.Contains(w)).ToArray();

    public static bool SimilarTitles(string a, string b)
    {
        // Classes with different codes are different, however alike the rest is ("SP 101: Intro to VERA's Screen Print
        // Studio" and "RS 101: Intro to VERA's Recording Studio" on the same evening).
        var (ca, cb) = (ClassCode().Match(a), ClassCode().Match(b));
        if (ca.Success && cb.Success
            && (ca.Groups["number"].Value != cb.Groups["number"].Value
                || !ca.Groups["subject"].Value.Equals(cb.Groups["subject"].Value, StringComparison.OrdinalIgnoreCase))) return false;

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

/// <summary>What happened to the events found on one events page.</summary>
/// <param name="Past">Found events whose date has passed.</param>
/// <param name="TooFar">Found events further ahead than the bot looks (EventBot:MaxDaysAhead).</param>
/// <param name="Merged">Dates folded into a repeating suggestion (see RepeatFinder), beyond its first date.</param>
/// <param name="LinksAdded">Calendar events that had no link and got the one found for them.</param>
/// <param name="Updated">Known events (waiting or on the calendar) whose description or flyer was updated from the venue.</param>
public record AddResult(List<EventSuggestion> Added, int Duplicates, int Past, int TooFar, int Merged = 0, int LinksAdded = 0, int Updated = 0);

/// <summary>
/// A repeating event on the calendar (Leon's request, Dec 11). A found event with a similar title at the same location,
/// on a date from the series' first date to its last, counts as one of its dates even when the rule doesn't land on that
/// day (venues add and skip dates), so it isn't suggested; instead the series gets its link.
/// </summary>
/// <param name="Last">The series' last date when it ends (UNTIL/COUNT), else null.</param>
/// <param name="Dates">Its dates (skipped ones left out) from yesterday to past the bot's range, to report differences.</param>
public sealed record KnownSeries(Guid Id, string Title, string Location, DateOnly First, DateOnly? Last, IReadOnlySet<DateOnly> Dates);

// Turns events the bot's readers found into pending suggestions: skips past/far-off events and duplicates, picks the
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

    /// <summary>SourceKey of suggestions read from an EventsCalendar.co widget's feed (EventsCalendarFeed, e.g. Asylum's), where SourceUrl is the date's Eventbrite page.</summary>
    public const string EventsCalendarSourceKey = "events-calendar";

    /// <summary>SourceKey of suggestions read from an Instagram post's caption (CaptionReader); SourceUrl is the post.
    /// Not an own-page source: one post can announce several events, so duplicates go by title and date.</summary>
    public const string InstagramSourceKey = "instagram";

    /// <summary>SourceKey of suggestions read from a calendar feed (.ics, e.g. a venue's public Google Calendar).
    /// Entries rarely have their own page, so this isn't an own-page source: duplicates go by title and date.</summary>
    public const string IcsSourceKey = "ics";

    /// <summary>SourceKey of suggestions read from a Stranger Tickets calendar (StrangerTicketsCalendar, The Egyptian's),
    /// where SourceUrl is the show's ticket page.</summary>
    public const string StrangerTicketsSourceKey = "stranger-tickets";

    /// <summary>SourceKey of suggestions read from a flyer wall (FlyerWallEvents, Seattle Area Punk Shows), where SourceUrl
    /// is the show's ticket page. The flyer's address tells shows apart first (see EventBot).</summary>
    public const string FlyerWallSourceKey = "flyer-wall";

    /// <summary>SourceKey of suggestions read from a Wix site's event data (WixCollectionEvents, CC's), where SourceUrl is
    /// the event's page (or the events page) with the event's date and number added.</summary>
    public const string WixSourceKey = "wix";

    /// <summary>SourceKey of a suggestion from an Instagram post whose caption names no date (its date is a placeholder,
    /// so it doesn't expire like the others: see EventBot.ExpirePastSuggestionsAsync).</summary>
    public const string InstagramNoDateSourceKey = "instagram-nodate";

    /// <summary>
    /// Sources whose SourceUrl is the event's own page (or ticket page), so the link alone tells events apart.
    /// An event from such a source that had no link of its own is saved with "-nolink" added to the key instead,
    /// since its SourceUrl is then the whole events page, shared with other events.
    /// </summary>
    private static bool HasOwnPage(string sourceKey) =>
        sourceKey is ListedSourceKey or PartifulSourceKey or StructuredSourceKey or EventsCalendarSourceKey or FlyerWallSourceKey
            or StrangerTicketsSourceKey or WixSourceKey;

    /// <summary>The suggested event's own page, to fill in the event form's link, or empty when there isn't one.</summary>
    /// Instagram posts count too (Leon's request), as the only link there is; a venue's own page replaces it later
    /// (see AddLinkAsync), and calendar events' links aren't used to spot duplicates.
    public static string EventLinkOf(EventSuggestion s) =>
        (HasOwnPage(s.SourceKey) || s.SourceKey is InstagramSourceKey or InstagramNoDateSourceKey) && EventLimits.IsWebUrl(s.SourceUrl)
            ? s.SourceUrl
            : string.Empty;

    private const string NoLinkSuffix = "-nolink";

    private readonly EventsDbContext db;
    private readonly EventImages images;
    private readonly List<KnownEvent> known;
    private readonly int maxDaysAhead;

    private readonly KeywordMatcher keywords;
    private readonly List<KnownSeries> series;
    private readonly List<string> seriesNotes = [];
    // What this check already refreshed (an event can be found on several pages or dates), and flyers it replaced.
    private readonly HashSet<Guid> refreshed = [];
    private readonly List<string> replacedImages = [];

    private SuggestionBuilder(EventsDbContext db, EventImages images, List<Category> categories, List<Location> locations,
        List<KnownEvent> known, List<KnownSeries> series, DateOnly today, int maxDaysAhead)
    {
        this.db = db;
        this.series = series;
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

    /// <summary>The source being read (a page listing many venues), or null while reading a location's own pages.</summary>
    public Source? Source { get; set; }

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
            .Select(e => new { e.Id, e.Title, e.Start, e.End, e.Location, e.Recurrence, e.ExcludedDates, e.Link }).ToListAsync(ct);
        // An Instagram post as the link is a stand-in: the event's own page, when a venue's list has one, replaces it.
        var needLink = eventRows.Where(e => e.Recurrence == "" && (e.Link == "" || InstagramHandle.IsInstagramUrl(e.Link)))
            .Select(e => e.Id).ToHashSet();
        var eventIds = eventRows.Select(e => e.Id).ToHashSet();
        var events = eventRows.Select(e => new
        {
            e.Title, e.Start, e.End, e.Location, e.Recurrence, Link = "",
            NeedsLink = needLink.Contains(e.Id) ? e.Id : (Guid?)null,
            EventId = (Guid?)e.Id, PendingId = (Guid?)null,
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
                Link = s.SourceKey == ListedSourceKey || s.SourceKey == PartifulSourceKey || s.SourceKey == StructuredSourceKey
                       || s.SourceKey == EventsCalendarSourceKey || s.SourceKey == FlyerWallSourceKey
                       || s.SourceKey == StrangerTicketsSourceKey || s.SourceKey == WixSourceKey ? s.SourceUrl : "",
                s.Status, s.EventId, s.Id,
            })
            .ToListAsync(ct);

        // Skipped dates of a repeating event count as known too, so the bot doesn't bring back a date the admin took out.
        var known = new List<KnownEvent>();
        var all = events.Concat(suggestions.Select(s => new
        {
            s.Title, s.Start, s.End, s.Location, s.Recurrence, s.Link,
            NeedsLink = s.Status == SuggestionStatus.Approved && s.EventId is { } id && needLink.Contains(id) ? s.EventId : null,
            EventId = s.Status == SuggestionStatus.Approved && s.EventId is { } eid && eventIds.Contains(eid) ? s.EventId : null,
            PendingId = s.Status == SuggestionStatus.Pending ? (Guid?)s.Id : null,
        }));
        foreach (var x in all)
        {
            foreach (var (start, _) in Series.Occurrences(x.Start, x.End, x.Recurrence, string.Empty,
                         today.AddDays(-1), today.AddDays(maxDaysAhead + 7)))
            {
                known.Add(new KnownEvent(x.Title, start, x.Location, x.Link, x.NeedsLink, x.EventId, x.PendingId));
            }
        }

        var series = new List<KnownSeries>();
        foreach (var e in eventRows.Where(e => e.Recurrence != "" && e.Location.Trim() != ""))
        {
            if (!RecurrenceRule.TryParse(e.Recurrence, out var rule, out _)) continue;
            var first = DateOnly.FromDateTime(e.Start);
            rule = rule.ForStart(first);
            DateOnly? last = rule.Until is not null || rule.Count is not null
                ? rule.Dates(first, first, first.AddDays(11_000)).Select(d => (DateOnly?)d).LastOrDefault() ?? first
                : null;
            var dates = Series.Occurrences(e.Start, e.End, e.Recurrence, e.ExcludedDates, today.AddDays(-1), today.AddDays(maxDaysAhead + 7))
                .Select(o => DateOnly.FromDateTime(o.Start)).ToHashSet();
            series.Add(new KnownSeries(e.Id, e.Title, e.Location, first, last, dates));
        }

        return new SuggestionBuilder(
            db,
            images,
            await db.Categories.AsNoTracking().OrderBy(c => c.SortOrder).ThenBy(c => c.Name).ToListAsync(ct),
            await db.Locations.AsNoTracking().OrderBy(l => l.Name).ToListAsync(ct),
            known,
            series,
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
        int duplicates = 0, past = 0, tooFar = 0, linksAdded = 0, updated = 0;
        var refresh = CanRefresh(sourceKey);
        var seriesFound = new Dictionary<KnownSeries, List<FoundEvent>>();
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
                if (date < Today) past++;
                else tooFar++;
                continue;
            }

            var (locationId, locationName) = PickLocation(location, f.Venue);
            if (SeriesOf(f.Title, locationName, date) is { } onCalendar)
            {
                duplicates++;
                if (!seriesFound.TryGetValue(onCalendar, out var list)) seriesFound[onCalendar] = list = [];
                list.Add(f);
                continue;
            }
            if (IsKnown(f, locationName, lastDay))
            {
                duplicates++;
                if (await AddLinkAsync(f, locationName, sourceUrl, ct)) linksAdded++;
                if (refresh) updated += await RefreshKnownAsync(f, locationName, download, ct);
                continue;
            }
            fresh.Add(new Candidate(f, locationId, locationName));
        }

        // An event listed on several dates in a steady pattern becomes one repeating suggestion.
        // Not on a flyer wall: its titles are mostly "Show at <venue>", so different shows would look like one event.
        var merged = 0;
        var candidates = sourceKey == FlyerWallSourceKey ? fresh : RepeatFinder.Combine(fresh, out merged);

        foreach (var c in candidates)
        {
            var f = c.Event;
            var (locationId, locationName) = (c.LocationId, c.LocationName);

            // Category keywords decide. Events hold one category, so the first match (in filter-bar order) wins.
            // With no keyword match, keep the category the reader gave (if any), if listed.
            var matches = keywords.Match(f.Title, f.Description);
            var category = matches.Count > 0 ? matches[0] : EventLimits.NormalizeCategory(f.Category);
            if (!Categories.Contains(category)) category = string.Empty;
            // Nothing matched: the source's own first category (the form adds the rest).
            if (category.Length == 0 && Source is not null)
            {
                category = EventCategories.Parse(Source.Categories).FirstOrDefault(Categories.Contains) ?? string.Empty;
            }

            var image = string.Empty;
            var imageUrl = string.Empty;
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
                if (name.Length > 0) imageUrl = Cut(f.ImageUrl, SuggestionBuilderLimits.ImageUrlMax);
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
                SourceId = Source?.Id,
                Location = Cut(locationName, EventLimits.LocationMax),
                Title = Cut(f.Title, EventLimits.TitleMax),
                Description = Cut(f.Description, EventLimits.DescriptionMax),
                Category = category,
                Image = image,
                ImageUrl = imageUrl,
                Start = f.Start,
                End = f.End,
                TimeUnknown = !f.TimeStated,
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

        foreach (var (s, found) in seriesFound)
        {
            if (await UpdateSeriesLinkAsync(s, found, sourceUrl, ct)) linksAdded++;
            NoteSeriesDifferences(s, found);
            // The series takes the description and flyer of its next date, like its link.
            var next = found.Where(f => DateOnly.FromDateTime(f.Start) >= Today).MinBy(f => f.Start);
            if (refresh && next is not null && await RefreshEventAsync(s.Id, next, download, ct)) updated++;
        }

        return new AddResult(added, duplicates, past, tooFar, merged, linksAdded, updated);
    }

    /// <summary>Flyer files replaced by newer ones this check, to delete once saved if nothing else uses them. Clears them.</summary>
    public List<string> TakeReplacedImages()
    {
        var list = replacedImages.Distinct().ToList();
        replacedImages.Clear();
        return list;
    }

    // Updates come only from the readers that know which event is which (own pages, regular nights); older suggestions
    // read by AI (before Dec 2026) or pasted aren't updated.
    private static bool CanRefresh(string sourceKey) =>
        HasOwnPage(sourceKey) || sourceKey == RegularNightsSourceKey || sourceKey == IcsSourceKey;

    // A found event that's already known: update its description and flyer where the venue changed or added them, on
    // the waiting suggestion and/or the calendar event it matches. Matching as for links: the same own page decides;
    // else only when one event (and at most one waiting suggestion) matches by date and title. Returns how many changed.
    private async Task<int> RefreshKnownAsync(FoundEvent f, string locationName,
        Func<string, CancellationToken, Task<byte[]?>>? download, CancellationToken ct)
    {
        var link = f.Link.Trim();
        var matches = known.Where(k => (k.EventId is not null || k.PendingSuggestionId is not null)
                                       && k.LooksLike(f.Title, f.Start, locationName, link)).ToList();
        var exact = matches.Where(k => link.Length > 0 && k.Link == link).ToList();
        if (exact.Count > 0) matches = exact;

        var eventIds = matches.Select(k => k.EventId).OfType<Guid>().Distinct().ToList();
        var pendingIds = matches.Select(k => k.PendingSuggestionId).OfType<Guid>().Distinct().ToList();
        if (eventIds.Count > 1 || pendingIds.Count > 1) return 0;

        var changed = 0;
        if (pendingIds.Count == 1 && await RefreshPendingAsync(pendingIds[0], f, download, ct)) changed++;
        if (eventIds.Count == 1 && await RefreshEventAsync(eventIds[0], f, download, ct)) changed++;
        return changed;
    }

    // A waiting suggestion: nobody has edited it, so take the venue's description and flyer as they are now.
    private async Task<bool> RefreshPendingAsync(Guid id, FoundEvent f, Func<string, CancellationToken, Task<byte[]?>>? download,
        CancellationToken ct)
    {
        if (!refreshed.Add(id)) return false;
        var s = await db.EventSuggestions.FindAsync([id], ct);
        if (s is null || s.Status != SuggestionStatus.Pending) return false;

        var changed = false;
        var description = Cut(f.Description, EventLimits.DescriptionMax);
        if (description.Length > 0 && !SameText(description, s.Description))
        {
            s.Description = description;
            changed = true;
        }

        var url = Cut(f.ImageUrl, SuggestionBuilderLimits.ImageUrlMax);
        if (url.Length > 0 && url != s.ImageUrl)
        {
            if (s.Image.Length > 0 && s.ImageUrl.Length == 0)
            {
                s.ImageUrl = url; // found before flyer addresses were kept: remember this one to compare next time
            }
            else if (await DownloadAsync(url, download, ct) is { } image)
            {
                if (s.Image.Length > 0) replacedImages.Add(s.Image);
                (s.Image, s.ImageUrl) = (image, url);
                changed = true;
            }
        }
        return changed;
    }

    // A calendar event: fill an empty description or flyer; replace them only while they're still what the bot found
    // before (kept on the approved suggestion the event came from), so the admin's own edits are never overwritten.
    // Events added by hand (no suggestion) only get what's missing.
    private async Task<bool> RefreshEventAsync(Guid id, FoundEvent f, Func<string, CancellationToken, Task<byte[]?>>? download,
        CancellationToken ct)
    {
        if (!refreshed.Add(id)) return false;
        var e = await db.Events.FindAsync([id], ct);
        if (e is null) return false;
        var found = await db.EventSuggestions
            .Where(s => s.EventId == id && s.Status == SuggestionStatus.Approved)
            .OrderByDescending(s => s.ReviewedUtc)
            .FirstOrDefaultAsync(ct);

        var changed = false;
        var description = Cut(f.Description, EventLimits.DescriptionMax);
        if (description.Length > 0)
        {
            var untouched = found is not null && SameText(e.Description, found.Description);
            if (e.Description.Length == 0 || (untouched && !SameText(description, found!.Description)))
            {
                e.Description = description;
                changed = true;
            }
            if (found is not null) found.Description = description;
        }

        var url = Cut(f.ImageUrl, SuggestionBuilderLimits.ImageUrlMax);
        if (url.Length > 0)
        {
            // A new flyer address, and the event still shows the flyer the bot gave it (not one the admin swapped in).
            var newFlyer = found is not null && found.ImageUrl.Length > 0 && found.ImageUrl != url && e.Image == found.Image;
            if ((e.Image.Length == 0 || newFlyer) && await DownloadAsync(url, download, ct) is { } image)
            {
                if (e.Image.Length > 0) replacedImages.Add(e.Image);
                e.Image = image;
                if (found is not null) found.Image = image;
                changed = true;
            }
            if (found is not null) found.ImageUrl = url;
        }

        if (changed) e.UpdatedUtc = DateTime.UtcNow;
        return changed;
    }

    private async Task<string?> DownloadAsync(string url, Func<string, CancellationToken, Task<byte[]?>>? download, CancellationToken ct)
    {
        if (download is null) return null;
        var bytes = await download(url, ct);
        if (bytes is null) return null;
        var name = await images.SaveAsync(bytes, ct);
        return string.IsNullOrEmpty(name) ? null : name;
    }

    // Same text apart from spacing (so re-reading a page doesn't count as a change).
    private static bool SameText(string a, string b) =>
        string.Join(' ', a.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        == string.Join(' ', b.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>Notes about repeating events whose dates differ from the venue's, for the check log. Clears them.</summary>
    public List<string> TakeSeriesNotes()
    {
        var notes = seriesNotes.ToList();
        seriesNotes.Clear();
        return notes;
    }

    /// <summary>
    /// Dismisses waiting suggestions that are dates of a repeating event on the calendar (see KnownSeries), e.g. ones
    /// found before the admin made the repeating event. Returns them; the caller saves and cleans up their images.
    /// </summary>
    public async Task<List<EventSuggestion>> DismissPendingCoveredBySeriesAsync(CancellationToken ct)
    {
        var covered = new List<EventSuggestion>();
        if (series.Count == 0) return covered;
        var now = DateTime.UtcNow;
        foreach (var s in await db.EventSuggestions.Where(s => s.Status == SuggestionStatus.Pending).ToListAsync(ct))
        {
            if (SeriesOf(s.Title, s.Location, DateOnly.FromDateTime(s.Start)) is null) continue;
            s.Status = SuggestionStatus.Dismissed;
            s.ReviewedUtc = now;
            covered.Add(s);
        }
        return covered;
    }

    // The repeating event on the calendar that a found event belongs to, if any.
    private KnownSeries? SeriesOf(string title, string locationName, DateOnly date) =>
        series.FirstOrDefault(s => date >= s.First && (s.Last is null || date <= s.Last)
                                   && EventLimits.SameLocation(s.Location, locationName)
                                   && KnownEvent.SimilarTitles(s.Title, title));

    // Gives a repeating event the link of its next date found (venues like Asylum have one page per date). An empty
    // link is filled; a link to the same site (an earlier date's page) is moved on; a link to another site is the
    // admin's choice and is kept. The caller saves.
    private async Task<bool> UpdateSeriesLinkAsync(KnownSeries s, List<FoundEvent> found, string sourceUrl, CancellationToken ct)
    {
        var link = found
            .Where(f => DateOnly.FromDateTime(f.Start) >= Today)
            .OrderBy(f => f.Start)
            .Select(f => f.Link.Trim())
            .FirstOrDefault(l => l.Length > 0 && l.Length <= EventLimits.UrlMax && l != sourceUrl && EventLimits.IsWebUrl(l));
        if (link is null) return false;

        var e = await db.Events.FindAsync([s.Id], ct);
        if (e is null || e.Link == link) return false;
        if (e.Link.Length > 0 && !InstagramHandle.IsInstagramUrl(e.Link) && (!Uri.TryCreate(e.Link, UriKind.Absolute, out var current)
                                  || !current.Host.Equals(new Uri(link).Host, StringComparison.OrdinalIgnoreCase))) return false;
        e.Link = link;
        e.UpdatedUtc = DateTime.UtcNow;
        return true;
    }

    // "SCULPT & SIP: the venue lists Jan 7, May 13, which your repeating event doesn't have; yours has Dec 31, which
    // the venue doesn't list." Only within the dates the venue's list covers.
    private void NoteSeriesDifferences(KnownSeries s, List<FoundEvent> found)
    {
        var listed = found.Select(f => DateOnly.FromDateTime(f.Start)).Where(d => d >= Today).ToHashSet();
        if (listed.Count == 0) return;
        var extra = listed.Where(d => !s.Dates.Contains(d)).Order().ToList();
        var (from, to) = (listed.Min(), listed.Max());
        var missing = listed.Count >= 2
            ? s.Dates.Where(d => d >= from && d <= to && !listed.Contains(d)).Order().ToList()
            : [];
        if (extra.Count == 0 && missing.Count == 0) return;

        var parts = new List<string>();
        if (extra.Count > 0) parts.Add($"the venue lists {Days(extra)}, which your repeating event doesn't have");
        if (missing.Count > 0) parts.Add($"yours has {Days(missing)}, which the venue doesn't list");
        seriesNotes.Add($"{s.Title}: {string.Join("; ", parts)}.");

        static string Days(List<DateOnly> days)
        {
            var shown = days.Take(6).Select(d => d.ToString("MMM d", System.Globalization.CultureInfo.InvariantCulture));
            return string.Join(", ", shown) + (days.Count > 6 ? $" and {days.Count - 6} more" : "");
        }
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
        if (e is null || (e.Link.Length > 0 && !InstagramHandle.IsInstagramUrl(e.Link)) || e.Recurrence.Length > 0) return false;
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

    // The given location; otherwise the listed location matching the venue as read; otherwise the venue as written.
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
