using System.Text;
using Events.Api.Data;
using Events.Api.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Events.Api.Services.Bot;

// Checks each location's events page and saves the events it finds as suggestions for an admin to review.
// Squarespace events lists (like Kremwerk's), pages listing regular nights in sentences (like Pony's), pages with
// schema.org event data (like Massive's) and pages linking to Partiful events (like The Eagle's) are read straight
// from the HTML, as are EventsCalendar.co feeds. Other pages are reported as unreadable: the bot uses no AI.
// Locations with an Instagram account also get their recent posts read (Business Discovery API), each caption by
// plain rules (CaptionReader).
// One run at a time; runs happen in the background.
public class EventBot(IServiceScopeFactory scopes, IHostApplicationLifetime lifetime, ILogger<EventBot> logger)
{
    public const string ImageClient = "event-bot-images";

    /// <summary>A post with no date in its caption is suggested only while this recent (older ones are long over).</summary>
    public const int MaxUndatedPostAgeDays = 14;

    /// <summary>Waiting suggestions from undated posts expire after this many days (their date is only a placeholder).</summary>
    public const int UndatedSuggestionDays = 30;

    private static string InstagramPostKey(string postId) => $"ig:{postId}";

    private readonly SemaphoreSlim gate = new(1, 1);

    public bool IsRunning => gate.CurrentCount == 0;

    /// <summary>A page to read: a location's own events page, or a source's (no location: its events name their venues).</summary>
    private sealed record PageToCheck(string Name, string Url, Location? Location);

    /// <summary>Starts a run in the background (all locations and sources, or one of them). Returns null if a run is already going.</summary>
    /// <param name="includeDismissed">
    /// Suggest again what the admin dismissed before, and re-read pages already read (a "start over" check).
    /// </param>
    public async Task<BotRun?> StartAsync(int? locationId, string trigger, bool includeDismissed = false, int? sourceId = null)
    {
        if (!await gate.WaitAsync(0)) return null;
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<EventsDbContext>();
            var scopeName = sourceId is not null
                ? await db.Sources.Where(x => x.Id == sourceId).Select(x => x.Name).FirstOrDefaultAsync() ?? "Unknown source"
                : locationId is null
                ? "All locations"
                : await db.Locations.Where(l => l.Id == locationId).Select(l => l.Name).FirstOrDefaultAsync() ?? "Unknown location";

            var run = new BotRun { Trigger = trigger, Scope = scopeName, StartedUtc = DateTime.UtcNow };
            db.BotRuns.Add(run);
            await db.SaveChangesAsync();

            _ = Task.Run(() => RunThenReleaseAsync(run.Id, locationId, sourceId, includeDismissed));
            return run;
        }
        catch
        {
            gate.Release();
            throw;
        }
    }

    /// <summary>
    /// Checks every location and waits until the check is done (the scheduled bot job in Azure, which then exits).
    /// Returns false if a check was already running in this process.
    /// </summary>
    public async Task<bool> RunNowAsync(string trigger, CancellationToken ct)
    {
        if (!await gate.WaitAsync(0, ct)) return false;
        try
        {
            int runId;
            using (var scope = scopes.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<EventsDbContext>();
                var run = new BotRun { Trigger = trigger, Scope = "All locations", StartedUtc = DateTime.UtcNow };
                db.BotRuns.Add(run);
                await db.SaveChangesAsync(ct);
                runId = run.Id;
            }
            await RunAsync(runId, null, null, includeDismissed: false, ct);
            return true;
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task RunThenReleaseAsync(int runId, int? locationId, int? sourceId, bool includeDismissed)
    {
        try
        {
            await RunAsync(runId, locationId, sourceId, includeDismissed, lifetime.ApplicationStopping);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Event bot run {RunId} failed", runId);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task RunAsync(int runId, int? locationId, int? sourceId, bool includeDismissed, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<EventsDbContext>();
        var images = sp.GetRequiredService<EventImages>();
        var web = sp.GetRequiredService<WebPageReader>();
        var instagram = sp.GetRequiredService<InstagramClient>();
        var imageHttp = sp.GetRequiredService<IHttpClientFactory>().CreateClient(ImageClient);
        var options = sp.GetRequiredService<IOptionsMonitor<EventBotOptions>>().CurrentValue;
        var run = await db.BotRuns.FirstAsync(r => r.Id == runId, ct);
        var log = new StringBuilder();

        // Every log entry of this run (Instagram's and the image cleanup's too) carries the run's id, scope and trigger,
        // so one query finds the whole run (docs/LOGS.md).
        using var logScope = logger.BeginScope(new Dictionary<string, object>
        {
            ["BotRunId"] = runId,
            ["BotRunScope"] = run.Scope,
            ["BotRunTrigger"] = run.Trigger,
        });
        logger.LogInformation("Event bot run {RunId} started: {Scope} ({Trigger}{Extra})",
            runId, run.Scope, run.Trigger, includeDismissed ? ", including dismissed events" : "");

        // A line of the run's details (the "Details of the last check" text in To review), also logged.
        void Note(string line)
        {
            log.AppendLine(line);
            run.Log = log.ToString();
            logger.LogInformation("Event bot run {RunId}: {Line}", runId, line);
        }

        // A line about something that went wrong: the same, but logged as a warning.
        void Problem(string line)
        {
            log.AppendLine(line);
            run.Log = log.ToString();
            logger.LogWarning("Event bot run {RunId}: {Line}", runId, line);
        }

        try
        {
            await ExpirePastSuggestionsAsync(db, images, Seattle.Today, options.MaxDaysAhead, ct);
            var recategorized = await SuggestionBuilder.ApplyKeywordsToPendingAsync(db, ct);
            if (recategorized > 0)
            {
                await db.SaveChangesAsync(ct);
                Note($"Category keywords gave {Plural(recategorized, "waiting event")} a category.");
            }

            if (includeDismissed) Note("Including events you dismissed before.");

            // Normally dismissed events count as known, so they aren't suggested again; not when asked to include them.
            var builder = await SuggestionBuilder.CreateAsync(db, images, options.MaxDaysAhead, includeDismissed: !includeDismissed, ct);

            // Waiting suggestions that are dates of a repeating event made since they were found.
            var covered = await builder.DismissPendingCoveredBySeriesAsync(ct);
            if (covered.Count > 0)
            {
                await db.SaveChangesAsync(ct);
                foreach (var image in covered.Select(s => s.Image).Where(i => i.Length > 0).Distinct())
                {
                    await ImageCleanup.DeleteIfUnusedAsync(db, images, image, logger, ct);
                }
                Note($"Dismissed {Plural(covered.Count, "waiting event")} already on the calendar as repeating events.");
            }
            var locations = builder.Locations
                .Where(l => sourceId == null && (l.EventsUrl != "" || l.Instagram != "") && (locationId == null || l.Id == locationId))
                .OrderBy(l => EventLimits.LocationSortKey(l.Name), StringComparer.OrdinalIgnoreCase)
                .ToList();
            var sources = locationId is not null
                ? []
                : await db.Sources.AsNoTracking().Where(x => sourceId == null || x.Id == sourceId).OrderBy(x => x.Name).ToListAsync(ct);
            if (locations.Count == 0 && sources.Count == 0)
            {
                Note(locationId is null
                    ? "No location has an events page or Instagram account yet, and there are no sources. Add one under Locations or Sources."
                    : "This location has no events page or Instagram account. Add one under Locations.");
            }

            var instagramOff = false;
            if (!instagram.IsConfigured && locations.Any(l => l.Instagram != ""))
            {
                Note("Instagram isn't connected yet (see docs/EVENT_BOT_SETUP.md), so Instagram accounts were skipped.");
                instagramOff = true;
            }

            foreach (var location in locations)
            {
                if (location.EventsUrl != "")
                {
                    await CheckAsync(location.Name, () => CheckPageAsync(new PageToCheck(location.Name, location.EventsUrl, location)));
                }
                if (location.Instagram != "" && !instagramOff)
                {
                    await CheckAsync($"{location.Name} (Instagram @{location.Instagram})", () => CheckInstagramAsync(location));
                }
            }

            // Pages listing events at many venues: each event keeps its own venue.
            foreach (var source in sources)
            {
                builder.Source = source;
                await CheckAsync(source.Name, () => CheckPageAsync(new PageToCheck(source.Name, source.Url, null)));
                builder.Source = null;
            }

            // One source of one location: its line in the log, saved before the next.
            async Task CheckAsync(string label, Func<Task<string>> check)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    Note($"{label}: {await check()}");
                    foreach (var note in builder.TakeSeriesNotes()) Note($"  {note}");
                }
                catch (InstagramException ex) when (ex.StopRun && !ct.IsCancellationRequested)
                {
                    Problem($"{label}: {ex.Message} Stopped reading Instagram for this check.");
                    run.Errors++;
                    instagramOff = true;
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    Problem($"{label}: {Describe(ex)}");
                    logger.LogDebug(ex, "Event bot run {RunId}: {Label} failed", runId, label);
                    run.Errors++;
                }
                await db.SaveChangesAsync(ct);
                // Flyers replaced by the venue's newer ones.
                foreach (var image in builder.TakeReplacedImages())
                {
                    await ImageCleanup.DeleteIfUnusedAsync(db, images, image, logger, ct);
                }
            }

            // The account's recent posts, each read once (remembered in ProcessedPosts as "ig:<post id>"). A caption that
            // names dates, a regular night or "tonight"/a weekday gives those events (CaptionReader); a recent post
            // with no date still comes in, dated today as a placeholder, for the admin to date from the flyer.
            async Task<string> CheckInstagramAsync(Location location)
            {
                var posts = await instagram.RecentPostsAsync(location.Instagram, ct);
                var keys = posts.Select(p => InstagramPostKey(p.Id)).ToList();
                var seen = (await db.ProcessedPosts.Where(p => keys.Contains(p.Key)).ToListAsync(ct))
                    .ToDictionary(p => p.Key);
                var undatedSince = Seattle.Now.AddDays(-MaxUndatedPostAgeDays);
                int fresh = 0, withDates = 0, undated = 0, added = 0, duplicates = 0, past = 0, tooFar = 0, merged = 0;

                foreach (var post in posts)
                {
                    var key = InstagramPostKey(post.Id);
                    if (seen.ContainsKey(key) && !includeDismissed) continue;
                    fresh++;

                    var found = CaptionReader.Read(post.Caption, post.Posted, post.ImageUrl);
                    var sourceKey = SuggestionBuilder.InstagramSourceKey;
                    if (found.Count > 0)
                    {
                        withDates++;
                    }
                    else if (post.Posted >= undatedSince)
                    {
                        found = [CaptionReader.Undated(post.Caption, builder.Today, post.ImageUrl, location.Instagram)];
                        sourceKey = SuggestionBuilder.InstagramNoDateSourceKey;
                        undated++;
                    }

                    var result = found.Count == 0
                        ? new AddResult([], 0, 0, 0)
                        : await builder.AddAsync(found, [], location, post.Permalink, sourceKey, ct,
                            (url, token) => DownloadOneAsync(imageHttp, url, EventImages.MaxBytes, token));
                    added += result.Added.Count;
                    duplicates += result.Duplicates;
                    past += result.Past;
                    tooFar += result.TooFar;
                    merged += result.Merged;

                    if (seen.TryGetValue(key, out var before))
                    {
                        before.EventsFound = result.Added.Count;
                        before.ProcessedUtc = DateTime.UtcNow;
                    }
                    else
                    {
                        db.ProcessedPosts.Add(new ProcessedPost
                        {
                            Key = key,
                            LocationId = location.Id,
                            EventsFound = result.Added.Count,
                            ProcessedUtc = DateTime.UtcNow,
                        });
                    }
                }
                run.PostsRead += fresh;
                run.EventsFound += added;

                var parts = new List<string>
                {
                    $"{Plural(posts.Count, "recent post")}",
                    fresh == posts.Count ? "all new to the bot" : $"{fresh} new to the bot",
                };
                if (fresh > 0)
                {
                    parts.Add($"{withDates} with a date in the caption");
                    if (undated > 0) parts.Add($"{undated} without (added with a placeholder date)");
                    parts.Add($"{Plural(added, "event")} added");
                }
                if (duplicates > 0) parts.Add($"{duplicates} already known");
                if (past > 0 || tooFar > 0) parts.Add(RangeNote(past, tooFar)[2..]);
                if (merged > 0) parts.Add($"{Plural(merged, "more date")} folded into repeating events");
                return string.Join(", ", parts) + ".";
            }

            // The events in a calendar feed (.ics), from today on.
            async Task<string> AddFromFeedAsync(PageToCheck page, string ics, string what)
            {
                var feed = IcsEvents.Parse(ics, builder.Today);
                var result = await builder.AddAsync(feed.Events, [], page.Location, page.Url, SuggestionBuilder.IcsSourceKey, ct);
                run.PostsRead++;
                run.EventsFound += result.Added.Count;
                var parts = new List<string>
                {
                    $"{Plural(feed.Events.Count, "upcoming event")} in {what}" + (feed.Repeating > 0 ? $" ({feed.Repeating} repeating)" : ""),
                    $"{result.Added.Count} new",
                };
                if (result.Duplicates > 0) parts.Add($"{result.Duplicates} already known");
                if (result.Past > 0 || result.TooFar > 0) parts.Add(RangeNote(result.Past, result.TooFar)[2..]);
                if (result.LinksAdded > 0 || result.Updated > 0) parts.Add(LinksNote(result)[2..]);
                if (result.Merged > 0) parts.Add($"{Plural(result.Merged, "more date")} folded into repeating events");
                if (feed.Unsupported > 0) parts.Add($"{feed.Unsupported} repeat in a way the calendar can't hold (add those by hand)");
                return string.Join(", ", parts) + ".";
            }

            async Task<string> CheckEventsCalendarAsync(PageToCheck page, string projectId)
            {
                var (configJson, _) = await web.FetchAsync(EventsCalendarFeed.ConfigUrl(projectId), ct);
                var config = EventsCalendarFeed.ReadConfig(configJson, projectId)
                             ?? throw new BotSourceException("The page has an events calendar, but its settings couldn't be read.");
                if (config.EventbriteCalendars.Count == 0)
                {
                    throw new BotSourceException(config.OtherSources.Count > 0
                        ? $"The page's events calendar shows events from {string.Join(", ", config.OtherSources)}, which the bot can't read yet."
                        : "The page's events calendar isn't connected to any events the bot can read.");
                }

                // Pages of the feed, from now until the last day the bot suggests events for.
                var lastDay = builder.Today.AddDays(options.MaxDaysAhead + 1).ToDateTime(TimeOnly.MinValue);
                var listed = new List<FoundEvent>();
                var truncated = false;
                foreach (var calendarId in config.EventbriteCalendars)
                {
                    string? nextToken = null;
                    var fromUtc = DateTime.UtcNow.AddHours(-12);
                    for (var part = 0; ; part++)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (part == EventsCalendarFeed.MaxPages)
                        {
                            truncated = true;
                            break;
                        }
                        var (json, _) = await web.FetchAsync(EventsCalendarFeed.FeedUrl(config, calendarId, fromUtc, nextToken), ct);
                        var result = EventsCalendarFeed.ParsePage(json);
                        listed.AddRange(result.Events);
                        nextToken = result.NextToken;
                        if (nextToken is null || result.Events.Count == 0 || result.LastStart > lastDay) break;
                        await Task.Delay(300, ct); // gently
                    }
                }

                var fromCalendar = await builder.AddAsync(listed, [], page.Location, page.Url, SuggestionBuilder.EventsCalendarSourceKey, ct,
                    (url, token) => DownloadOneAsync(imageHttp, url, EventImages.MaxBytes, token));
                run.PostsRead++;
                run.EventsFound += fromCalendar.Added.Count;
                var parts = new List<string> { $"{Plural(listed.Count, "event")} in the page's events calendar", $"{fromCalendar.Added.Count} new" };
                if (fromCalendar.Duplicates > 0) parts.Add($"{fromCalendar.Duplicates} already known");
                if (fromCalendar.Past > 0 || fromCalendar.TooFar > 0) parts.Add(RangeNote(fromCalendar.Past, fromCalendar.TooFar)[2..]);
                if (fromCalendar.LinksAdded > 0 || fromCalendar.Updated > 0) parts.Add(LinksNote(fromCalendar)[2..]);
                if (fromCalendar.Merged > 0) parts.Add($"{Plural(fromCalendar.Merged, "more date")} folded into repeating events");
                if (config.OtherSources.Count > 0) parts.Add($"events from {string.Join(", ", config.OtherSources)} were skipped (not readable yet)");
                if (truncated) parts.Add($"only the first {EventsCalendarFeed.MaxPages * EventsCalendarFeed.PageSize} were read");
                return string.Join(", ", parts) + ".";
            }

            // Seattle's shows on the flyer wall. A flyer is one show, so ones already suggested are known by their flyer's
            // address (a ticket link can appear later, which would otherwise make it look like another event).
            async Task<string> CheckFlyerWallAsync(PageToCheck page, string html, Uri baseUri, string venueDataUrl)
            {
                var (venueData, _) = await web.FetchAsync(venueDataUrl, ct);
                var wall = FlyerWallEvents.Parse(html, venueData, baseUri, "Seattle")
                           ?? throw new BotSourceException("The page's list of venues couldn't be read, so the bot can't tell which shows are in Seattle.");

                var suggested = (await db.EventSuggestions.AsNoTracking()
                        .Where(x => x.ImageUrl != ""
                                    && (x.SourceKey == SuggestionBuilder.FlyerWallSourceKey
                                        || x.SourceKey == SuggestionBuilder.FlyerWallSourceKey + "-nolink")
                                    && (x.Status == SuggestionStatus.Pending
                                        || (x.Status == SuggestionStatus.Approved && (x.EventId == null || db.Events.Any(e => e.Id == x.EventId)))
                                        || (!includeDismissed && x.Status == SuggestionStatus.Dismissed)))
                        .Select(x => x.ImageUrl)
                        .ToListAsync(ct))
                    .ToHashSet();
                var unseen = wall.Events.Where(e => !suggested.Contains(e.ImageUrl)).ToList();

                var result = await builder.AddAsync(unseen, [], page.Location, page.Url, SuggestionBuilder.FlyerWallSourceKey, ct,
                    (url, token) => DownloadOneAsync(imageHttp, url, EventImages.MaxBytes, token));
                run.PostsRead++;
                run.EventsFound += result.Added.Count;
                var known = result.Duplicates + wall.Events.Count - unseen.Count;
                var parts = new List<string>
                {
                    $"{Plural(wall.Listed, "show")} on the page, {wall.Events.Count} in Seattle",
                    $"{result.Added.Count} new",
                };
                if (known > 0) parts.Add($"{known} already known");
                if (result.Past > 0 || result.TooFar > 0) parts.Add(RangeNote(result.Past, result.TooFar)[2..]);
                if (wall.Unplaced.Count > 0)
                {
                    parts.Add($"{wall.Unplaced.Count} left out because the city isn't known ({string.Join("; ", wall.Unplaced.Take(5))})");
                }
                return string.Join(", ", parts) + ".";
            }

            // Posters on the venue's own website (the location's link or events page) and its page of coming shows.
            async Task<Dictionary<string, string>> VenuePostersAsync(PageToCheck page)
            {
                var posters = new Dictionary<string, string>();
                var queue = new Queue<(string Url, bool Follow)>(new[] { page.Location?.Url, page.Url }
                    .Where(u => !string.IsNullOrWhiteSpace(u) && !IsInstagram(u)
                                && Uri.TryCreate(u, UriKind.Absolute, out var uri) && !StrangerTicketsCalendar.IsTicketSite(uri.Host))
                    .Distinct()
                    .Select(u => (u!, true)));
                var opened = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                while (queue.TryDequeue(out var next))
                {
                    if (!opened.Add(next.Url)) continue;
                    try
                    {
                        var (siteHtml, siteUri) = await web.FetchAsync(next.Url, ct);
                        foreach (var (id, url) in StrangerTicketsCalendar.FindPosters(siteHtml, siteUri)) posters.TryAdd(id, url);
                        if (!next.Follow) continue;
                        foreach (var more in StrangerTicketsCalendar.FindComingPages(siteHtml, siteUri)) queue.Enqueue((more, false));
                    }
                    catch (Exception ex) when ((ex is HttpRequestException or BotSourceException or TaskCanceledException)
                                               && !ct.IsCancellationRequested)
                    {
                        // The ticket pages' own posters are used instead.
                    }
                }
                return posters;
            }

            // A Stranger Tickets calendar. New shows are opened for their description and poster; ones already waiting or on
            // the calendar are checked for a better poster (SuggestionBuilder swaps it unless the admin picked another).
            async Task<string> CheckStrangerTicketsAsync(PageToCheck page, string html, Uri baseUri)
            {
                var shows = StrangerTicketsCalendar.Parse(html, baseUri);
                var posters = await VenuePostersAsync(page);
                var before = await db.EventSuggestions.AsNoTracking()
                    .Where(x => x.SourceKey == SuggestionBuilder.StrangerTicketsSourceKey)
                    .Select(x => new { x.SourceUrl, x.Status, OnCalendar = db.Events.Any(e => e.Id == x.EventId) })
                    .ToListAsync(ct);
                var active = before
                    .Where(x => x.Status == SuggestionStatus.Pending || (x.Status == SuggestionStatus.Approved && x.OnCalendar))
                    .Select(x => x.SourceUrl)
                    .ToHashSet();
                var dismissed = before.Where(x => x.Status == SuggestionStatus.Dismissed).Select(x => x.SourceUrl).ToHashSet();
                var lastDay = builder.Today.AddDays(options.MaxDaysAhead);
                int opened = 0, unreadable = 0;
                for (var i = 0; i < shows.Count && opened < StrangerTicketsCalendar.MaxPages; i++)
                {
                    var show = shows[i];
                    var date = DateOnly.FromDateTime(show.Start);
                    if (show.Link.Length == 0 || date < builder.Today || date > lastDay) continue;

                    var isActive = active.Contains(show.Link);
                    if (!isActive && dismissed.Contains(show.Link) && !includeDismissed) continue;
                    if (posters.TryGetValue(StrangerTicketsCalendar.EventId(show.Link), out var poster))
                    {
                        shows[i] = show = show with { ImageUrl = poster };
                        if (isActive) continue; // nothing else to look up
                    }

                    ct.ThrowIfCancellationRequested();
                    opened++;
                    try
                    {
                        var (showHtml, showUri) = await web.FetchAsync(show.Link, ct);
                        // A known show keeps the picture it has rather than getting the banner.
                        shows[i] = StrangerTicketsCalendar.AddDetails(show, showHtml, showUri, allowBanner: !isActive);
                    }
                    catch (Exception ex) when ((ex is HttpRequestException or BotSourceException or TaskCanceledException)
                                               && !ct.IsCancellationRequested)
                    {
                        unreadable++; // still suggested, just without a description
                    }
                    await Task.Delay(300, ct); // one page at a time, gently
                }

                var result = await builder.AddAsync(shows, [], page.Location, page.Url, SuggestionBuilder.StrangerTicketsSourceKey, ct,
                    (url, token) => DownloadOneAsync(imageHttp, url, EventImages.MaxBytes, token));
                run.PostsRead++;
                run.EventsFound += result.Added.Count;
                var parts = new List<string> { $"{Plural(shows.Count, "show")} on the Stranger Tickets calendar", $"{result.Added.Count} new" };
                if (result.Duplicates > 0) parts.Add($"{result.Duplicates} already known");
                if (result.Past > 0 || result.TooFar > 0) parts.Add(RangeNote(result.Past, result.TooFar)[2..]);
                if (result.LinksAdded > 0 || result.Updated > 0) parts.Add(LinksNote(result)[2..]);
                if (result.Merged > 0) parts.Add($"{Plural(result.Merged, "more date")} folded into repeating events");
                if (unreadable > 0) parts.Add($"{unreadable} without details (their page didn't open)");
                return string.Join(", ", parts) + ".";
            }

            // A list whose events each have their own page with event data: opens those pages. Null when they have none.
            async Task<string?> CheckEventPagesAsync(PageToCheck page, List<string> links)
            {
                var read = new List<FoundEvent>();
                int opened = 0, unreadable = 0, pastInARow = 0;
                foreach (var link in links.Take(EventPageLinks.MaxPages))
                {
                    ct.ThrowIfCancellationRequested();
                    opened++;
                    try
                    {
                        var (eventHtml, eventUri) = await web.FetchAsync(link, ct);
                        // The page's own event: the one that names this page, else the first.
                        var onPage = StructuredEvents.Parse(eventHtml, eventUri);
                        var own = onPage.FirstOrDefault(e => e.Link.TrimEnd('/').Equals(link, StringComparison.OrdinalIgnoreCase)) ?? onPage.FirstOrDefault();
                        if (own is null)
                        {
                            unreadable++;
                        }
                        else
                        {
                            read.Add(own.Link.Length > 0 ? own : own with { Link = link });
                            pastInARow = DateOnly.FromDateTime(own.End ?? own.Start) < builder.Today ? pastInARow + 1 : 0;
                        }
                    }
                    catch (Exception ex) when ((ex is HttpRequestException or BotSourceException or TaskCanceledException)
                                               && !ct.IsCancellationRequested)
                    {
                        unreadable++;
                    }
                    if (read.Count == 0 && opened >= EventPageLinks.GiveUpAfter) return null;
                    if (pastInARow >= EventPageLinks.StopAfterPast && read.Count > pastInARow) break;
                    await Task.Delay(300, ct); // one page at a time, gently
                }
                if (read.Count == 0) return null;

                var result = await builder.AddAsync(read, [], page.Location, page.Url, SuggestionBuilder.StructuredSourceKey, ct,
                    (url, token) => DownloadOneAsync(imageHttp, url, EventImages.MaxBytes, token));
                run.PostsRead++;
                run.EventsFound += result.Added.Count;
                var parts = new List<string> { $"{Plural(opened, "event page")} read, {result.Added.Count} new" };
                if (result.Duplicates > 0) parts.Add($"{result.Duplicates} already known");
                if (result.Past > 0 || result.TooFar > 0) parts.Add(RangeNote(result.Past, result.TooFar)[2..]);
                if (result.LinksAdded > 0 || result.Updated > 0) parts.Add(LinksNote(result)[2..]);
                if (result.Merged > 0) parts.Add($"{Plural(result.Merged, "more date")} folded into repeating events");
                if (unreadable > 0) parts.Add($"{unreadable} without event data");
                if (links.Count > EventPageLinks.MaxPages) parts.Add($"only the first {EventPageLinks.MaxPages} pages were read");
                return string.Join(", ", parts) + ".";
            }

            // A Wix site's event data (CC's). An event keeps the link it was first found with, so it's still recognised
            // when the venue later gives it a page of its own.
            async Task<string> CheckWixAsync(PageToCheck page, WixCollectionEvents.Result wix)
            {
                var links = (await db.EventSuggestions.AsNoTracking()
                        .Where(x => x.SourceKey == SuggestionBuilder.WixSourceKey)
                        .Select(x => x.SourceUrl)
                        .ToListAsync(ct))
                    .GroupBy(WixCollectionEvents.EventKey)
                    .ToDictionary(g => g.Key, g => g.First());
                var listed = wix.Events
                    .Select(e => links.TryGetValue(WixCollectionEvents.EventKey(e.Link), out var link) ? e with { Link = link } : e)
                    .ToList();

                var result = await builder.AddAsync(listed, [], page.Location, page.Url, SuggestionBuilder.WixSourceKey, ct,
                    (url, token) => DownloadOneAsync(imageHttp, url, EventImages.MaxBytes, token));
                run.PostsRead++;
                run.EventsFound += result.Added.Count;
                var parts = new List<string> { $"{Plural(listed.Count, "event")} in the site's event data", $"{result.Added.Count} new" };
                if (result.Duplicates > 0) parts.Add($"{result.Duplicates} already known");
                if (result.Past > 0 || result.TooFar > 0) parts.Add(RangeNote(result.Past, result.TooFar)[2..]);
                if (result.LinksAdded > 0 || result.Updated > 0) parts.Add(LinksNote(result)[2..]);
                if (result.Merged > 0) parts.Add($"{Plural(result.Merged, "more date")} folded into repeating events");
                if (wix.NotLoaded > 0) parts.Add($"{wix.NotLoaded} more on the site that the page doesn't show at first");
                return string.Join(", ", parts) + ".";
            }

            async Task<string> CheckPageAsync(PageToCheck page)
            {
                if (IsInstagram(page.Url))
                {
                    throw new BotSourceException("Instagram pages can't be read automatically. Use a website or ticket page instead.");
                }

                var (html, baseUri) = await web.FetchAsync(page.Url, ct);

                // The events page is itself a calendar feed (.ics): read it.
                if (IcsEvents.LooksLikeIcs(html))
                {
                    return await AddFromFeedAsync(page, html, "the calendar feed");
                }

                // A Stranger Tickets calendar, or a venue's website linking to its own (The Egyptian's).
                if (StrangerTicketsCalendar.LooksLikeCalendar(html))
                {
                    return await CheckStrangerTicketsAsync(page, html, baseUri);
                }
                if (page.Location is not null && StrangerTicketsCalendar.FindCalendarLink(html) is { } calendarUrl)
                {
                    var (calendarHtml, calendarUri) = await web.FetchAsync(calendarUrl, ct);
                    if (!StrangerTicketsCalendar.LooksLikeCalendar(calendarHtml))
                    {
                        throw new BotSourceException("The page links to a Stranger Tickets calendar, but it couldn't be read.");
                    }
                    return await CheckStrangerTicketsAsync(page, calendarHtml, calendarUri);
                }

                // A wall of flyers for shows at many venues (Seattle Area Punk Shows).
                if (FlyerWallEvents.FindVenueData(html, baseUri) is { } venueDataUrl)
                {
                    if (page.Location is not null)
                    {
                        throw new BotSourceException("This page lists shows at many venues. Add it under Sources instead, and remove it from this location.");
                    }
                    return await CheckFlyerWallAsync(page, html, baseUri, venueDataUrl);
                }

                // Squarespace events list: read directly, every time (it's free; duplicates are skipped).
                if (SquarespaceEvents.LooksLikeEventList(html))
                {
                    var listed = SquarespaceEvents.Parse(html, baseUri, page.Name);
                    var direct = await builder.AddAsync(listed, [], page.Location, page.Url, SuggestionBuilder.ListedSourceKey, ct,
                        (url, token) => DownloadOneAsync(imageHttp, url, EventImages.MaxBytes, token));
                    run.PostsRead++;
                    run.EventsFound += direct.Added.Count;
                    return $"{Plural(listed.Count, "upcoming event")} on the page, {direct.Added.Count} new" +
                           (direct.Duplicates > 0 ? $", {direct.Duplicates} already known" : "") +
                           RangeNote(direct.Past, direct.TooFar) +
                           LinksNote(direct) +
                           (direct.Merged > 0 ? $", {Plural(direct.Merged, "more date")} folded into repeating events." : ".");
                }

                // A Wix site's own event data (CC's).
                var wix = WixCollectionEvents.Parse(html, baseUri);
                if (wix.Events.Count > 0)
                {
                    return await CheckWixAsync(page, wix);
                }

                // An EventsCalendar.co widget (like Asylum Collective's): its events load with JavaScript, so read its feed.
                if (EventsCalendarFeed.FindProjectId(html) is { } projectId)
                {
                    return await CheckEventsCalendarAsync(page, projectId);
                }

                // Regular nights in sentences ("2nd Fridays starting at 9pm…", like Pony's page): one repeating event each.
                var nights = RegularNights.Parse(html, baseUri, builder.Today);
                if (nights.Count > 0)
                {
                    var regular = await builder.AddAsync(nights, [], page.Location, page.Url, SuggestionBuilder.RegularNightsSourceKey, ct,
                        (url, token) => DownloadOneAsync(imageHttp, url, EventImages.MaxBytes, token));
                    run.PostsRead++;
                    run.EventsFound += regular.Added.Count;
                    return $"{Plural(nights.Count, "regular night")} on the page, {regular.Added.Count} new" +
                           (regular.Duplicates > 0 ? $", {regular.Duplicates} already known" : "") +
                           RangeNote(regular.Past, regular.TooFar) + LinksNote(regular) + ".";
                }

                // schema.org event data for search engines (like Massive's calendar): read directly, every time.
                var structured = StructuredEvents.Parse(html, baseUri);
                if (structured.Count > 0)
                {
                    var fromData = await builder.AddAsync(structured, [], page.Location, page.Url, SuggestionBuilder.StructuredSourceKey, ct,
                        (url, token) => DownloadOneAsync(imageHttp, url, EventImages.MaxBytes, token));
                    run.PostsRead++;
                    run.EventsFound += fromData.Added.Count;
                    return $"{Plural(structured.Count, "event")} in the page's event data, {fromData.Added.Count} new" +
                           (fromData.Duplicates > 0 ? $", {fromData.Duplicates} already known" : "") +
                           RangeNote(fromData.Past, fromData.TooFar) +
                           LinksNote(fromData) +
                           (fromData.Merged > 0 ? $", {Plural(fromData.Merged, "more date")} folded into repeating events." : ".");
                }

                // Flyers linking to Partiful events (like The Eagle's page): open each link and read the event there.
                var partiful = PartifulEvents.FindLinks(html, baseUri);
                if (partiful.Count > 0)
                {
                    var read = new List<FoundEvent>();
                    var unreadable = 0;
                    foreach (var link in partiful.Take(PartifulEvents.MaxEvents))
                    {
                        ct.ThrowIfCancellationRequested();
                        try
                        {
                            var (eventHtml, _) = await web.FetchAsync(link.Url, ct);
                            if (PartifulEvents.Parse(eventHtml, link) is { } partifulEvent) read.Add(partifulEvent);
                            else unreadable++;
                        }
                        catch (Exception ex) when ((ex is HttpRequestException or BotSourceException or TaskCanceledException)
                                                   && !ct.IsCancellationRequested)
                        {
                            unreadable++;
                        }
                        await Task.Delay(300, ct); // one page at a time, gently
                    }

                    var fromPartiful = await builder.AddAsync(read, [], page.Location, page.Url, SuggestionBuilder.PartifulSourceKey, ct,
                        (url, token) => DownloadOneAsync(imageHttp, url, EventImages.MaxBytes, token));
                    run.PostsRead++;
                    run.EventsFound += fromPartiful.Added.Count;
                    var parts = new List<string> { $"{Plural(partiful.Count, "Partiful event")} linked", $"{fromPartiful.Added.Count} new" };
                    if (fromPartiful.Duplicates > 0) parts.Add($"{fromPartiful.Duplicates} already known");
                    if (fromPartiful.Past > 0 || fromPartiful.TooFar > 0) parts.Add(RangeNote(fromPartiful.Past, fromPartiful.TooFar)[2..]);
                    if (fromPartiful.LinksAdded > 0 || fromPartiful.Updated > 0) parts.Add(LinksNote(fromPartiful)[2..]);
                    if (fromPartiful.Merged > 0) parts.Add($"{Plural(fromPartiful.Merged, "more date")} folded into repeating events");
                    if (unreadable > 0) parts.Add($"{unreadable} couldn't be read or aren't public");
                    if (partiful.Count > PartifulEvents.MaxEvents) parts.Add($"only the first {PartifulEvents.MaxEvents} were read");
                    return string.Join(", ", parts) + ".";
                }

                // A page that links to (or embeds) a calendar feed, like a "Subscribe to our events" Google Calendar link.
                if (IcsEvents.FindFeed(html, baseUri) is { } feedUrl)
                {
                    var (feed, _) = await web.FetchAsync(feedUrl, ct);
                    if (!IcsEvents.LooksLikeIcs(feed))
                    {
                        throw new BotSourceException("The page links to a calendar feed, but it couldn't be read (it may not be public).");
                    }
                    return await AddFromFeedAsync(page, feed,
                        feedUrl.Contains("calendar.google.com", StringComparison.OrdinalIgnoreCase)
                            ? "the page's Google Calendar"
                            : "the page's calendar feed");
                }

                // A list linking to its own event pages (like Quality Flea Center's), or class pages (like The Vera Project's).
                var eventPages = EventPageLinks.Find(html, baseUri);
                if (eventPages.Count > 0 && await CheckEventPagesAsync(page, eventPages) is { } fromEventPages)
                {
                    return fromEventPages;
                }

                // None of the bot's readers recognised the page. (The bot doesn't use AI to read pages.)
                throw new BotSourceException(
                    "The bot can't read this kind of events page yet. Add its events by hand, or ask for a reader for this site. " +
                    $"(It opened {baseUri.Host}{baseUri.AbsolutePath}, titled \"{PageTitle(html)}\", {html.Length / 1024} KB.)");
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            Note("Stopped: the app is shutting down.");
        }
        finally
        {
            run.FinishedUtc = DateTime.UtcNow;
            if (run.Log.Length > 8000) run.Log = run.Log[..8000];
            await db.SaveChangesAsync(CancellationToken.None);

            // The run's result as To review shows it ("Last checked …: N pages read, N events found, N problems"),
            // with the whole details text, in one entry. A warning when something went wrong.
            var level = run.Errors > 0 ? LogLevel.Warning : LogLevel.Information;
            logger.Log(level,
                "Event bot run {RunId} finished: {Scope} ({Trigger}) in {Seconds:0}s: {PagesRead}, {EventsFound}{ProblemsText}. Details:\n{Details}",
                runId, run.Scope, run.Trigger, (run.FinishedUtc.Value - run.StartedUtc).TotalSeconds,
                Plural(run.PostsRead, "page") + " read", Plural(run.EventsFound, "event") + " found",
                run.Errors > 0 ? $", {Plural(run.Errors, "problem")}" : "", run.Log.TrimEnd());
        }
    }

    // What the page calls itself, for the check's details: a blocked bot often gets a "Just a moment..." page instead.
    private static string PageTitle(string html)
    {
        var start = html.IndexOf("<title", StringComparison.OrdinalIgnoreCase);
        var open = start < 0 ? -1 : html.IndexOf('>', start);
        var close = open < 0 ? -1 : html.IndexOf("</title", open, StringComparison.OrdinalIgnoreCase);
        if (close < 0) return "no title";
        var title = string.Join(' ', System.Net.WebUtility.HtmlDecode(html[(open + 1)..close])
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return title.Length <= 80 ? title : title[..80] + "…";
    }

    private static bool IsInstagram(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && (uri.Host.Equals("instagram.com", StringComparison.OrdinalIgnoreCase)
            || uri.Host.EndsWith(".instagram.com", StringComparison.OrdinalIgnoreCase));

    private static async Task<byte[]?> DownloadOneAsync(HttpClient http, string url, long maxBytes, CancellationToken ct)
    {
        try
        {
            using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > maxBytes) return null;
            var bytes = await response.Content.ReadAsByteArrayAsync(ct);
            return bytes.Length <= maxBytes ? bytes : null;
        }
        catch (Exception ex) when ((ex is HttpRequestException or TaskCanceledException) && !ct.IsCancellationRequested)
        {
            return null; // the event is still suggested, just without a flyer
        }
    }

    // Pending suggestions whose date has passed are of no use: mark them expired and free their images.
    // A repeating one moves on to its next date instead, and only expires when it has none left.
    // Past waiting suggestions expire (repeating ones move on to their next date). So do one-offs further ahead than the
    // bot looks (MaxDaysAhead): expired ones don't count as known, so they're found again once they're in range.
    private async Task ExpirePastSuggestionsAsync(EventsDbContext db, EventImages images, DateOnly today, int maxDaysAhead,
        CancellationToken ct)
    {
        var cutoff = today.ToDateTime(TimeOnly.MinValue);
        var tooFar = today.AddDays(maxDaysAhead + 1).ToDateTime(TimeOnly.MinValue);
        // Undated Instagram posts have a placeholder date, so they wait until reviewed, up to UndatedSuggestionDays.
        var undatedCutoff = DateTime.UtcNow.AddDays(-UndatedSuggestionDays);
        var candidates = await db.EventSuggestions
            .Where(s => s.Status == SuggestionStatus.Pending
                        && ((s.SourceKey == SuggestionBuilder.InstagramNoDateSourceKey && s.CreatedUtc < undatedCutoff)
                            || (s.SourceKey != SuggestionBuilder.InstagramNoDateSourceKey
                                && ((s.End ?? s.Start) < cutoff || (s.Recurrence == "" && s.Start >= tooFar)))))
            .ToListAsync(ct);
        if (candidates.Count == 0) return;

        var past = new List<EventSuggestion>();
        foreach (var s in candidates)
        {
            if (s.Recurrence.Length > 0 && (s.End ?? s.Start) < cutoff)
            {
                var (start, end, rule) = (s.Start, s.End, s.Recurrence);
                if (Series.TryMoveTo(today, ref start, ref end, ref rule))
                {
                    (s.Start, s.End, s.Recurrence) = (start, end, rule);
                    continue;
                }
            }
            s.Status = SuggestionStatus.Expired;
            s.ReviewedUtc = DateTime.UtcNow;
            past.Add(s);
        }
        await db.SaveChangesAsync(ct);
        if (past.Count == 0) return;
        foreach (var image in past.Select(s => s.Image).Distinct())
        {
            await ImageCleanup.DeleteIfUnusedAsync(db, images, image, logger, ct);
        }
    }

    private static string Describe(Exception ex) => ex switch
    {
        BotSourceException or InstagramException => ex.Message,
        HttpRequestException => $"Couldn't open the events page ({ex.Message}).",
        TaskCanceledException => "The events page took too long to answer.",
        _ => $"Something went wrong ({ex.GetType().Name}: {ex.Message}).",
    };

    private static string Plural(int n, string word) => $"{n} {word}{(n == 1 ? "" : "s")}";

    // ", 3 past, 2 too far ahead": found events left out because of their date, or "" when none were.
    private static string RangeNote(int past, int tooFar) =>
        (past > 0 ? $", {past} past" : "") + (tooFar > 0 ? $", {tooFar} too far ahead" : "");

    // ", 3 links added to events already on the calendar", or "" when none were.
    private static string LinksNote(AddResult result) =>
        (result.LinksAdded > 0 ? $", {Plural(result.LinksAdded, "link")} added or updated on events already on the calendar" : "") +
        (result.Updated > 0 ? $", {Plural(result.Updated, "known event")} updated with the venue's new description or flyer" : "");
}
