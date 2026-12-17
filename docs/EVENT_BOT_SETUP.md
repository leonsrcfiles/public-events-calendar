# Event bot setup

The admin bar's **To review** button opens the place where found events wait for you. Nothing goes on the
public calendar until you press **Review & add**, and you can edit anything first. **Dismiss** hides a find for good.

The bot reads them from your locations' events pages. It has no AI: it only reads the kinds of pages it has a
reader for (below), and costs nothing to run.

1. **Events pages.** Each location can have an *Events page* (Admin → Locations): a web page that
   lists its upcoming events, like its website's calendar or a ticket page. The bot checks these when you press
   **Check now** (daily checks are off; see Settings).
   - **Squarespace events lists** (like Kremwerk's) are read straight from the page: exact times, room, flyer
     and description. Each event links to its own page on the venue's site.
     The Cuff's page is one too. Squarespace makes every event 1 hour long unless the venue sets an end, so when
     most events on a page last exactly 1 hour (The Cuff's), those ends are left off. Room labels that only repeat
     the venue's name ("Cuff Complex") are left out too.
   - **Pages that list regular nights in sentences** (like Pony's: "2nd Fridays starting at 9pm…") are also read
     straight from the page, free. Each night becomes one repeating event from its next date on ("Every Tuesday",
     "1st Thursday", "Last Wednesday"…), with its banner as the flyer. A night with no time stated comes in at 9 PM,
     marked "Time not stated". "Every other week" nights are left out, since the calendar can't repeat that way.
   - **Pages with event data for search engines** (schema.org, like Massive's calendar) are read free too: name,
     date, time, flyer and ticket link. Each event links to its ticket page. Cancelled events are skipped.
   - **Pages of flyers that link to Partiful** (like The Eagle's) are read free too: the bot opens each Partiful
     link and reads the event there (exact times, description, flyer). Each event links to its Partiful page.
     Private or cancelled Partiful events are skipped.
   - **EventsCalendar.co calendars** embedded in a page are read from their feed.
   - **Any other page** shows a note in the check details: "The bot can't read this kind of events page yet." Add
     its events by hand, or ask for a reader for that site (each new reader is a small code change).

Instagram isn't read: most venue accounts are age-restricted. Add those venues' events by hand.

An end more than a day after the start is usually a typo on the venue's site, so it's left off, with a note in
To review saying what the site said. Both skip events that are already on the calendar or waiting for review (same day, similar title). An event you
delete from the calendar can be found again. The daily check also skips events you dismissed before. To get those
back, tick **Include All** next to **Check now** (just for that check).

## Categories from keywords

Under **Categories**, each category has a **Keywords** box, for example `drag, drag king, drag queen, queens` for DRAG.
When the bot finds an event, it looks for those words in the event's title and description:

- Matching is by whole word or phrase, in any capitalization. `art` matches "ART walk" but not "party", and
  `trans` doesn't match "transmission". Add plurals and other variations yourself.
- An event has one category, so the **first matching category in the Categories list order** wins.
  Any other matches are listed in the event's notes in To review ("Keywords also match: …").
- With no keyword match, the category is left blank.
- Added keywords after events were found? The next check (or **Check now**) gives waiting events that have no
  category one from the keywords.

## Starting events pages

**KREMWERK** (https://www.kremwerk.com/upcoming) was filled in automatically as a test. For **PONY**, paste
https://www.ponyseattle.com/ into its Events page under Locations (a brand-new database fills it in by itself).
When you're ready, paste these too:

| Location | Events page |
|---|---|
| MASSIVE | https://www.massive.club/calendar |
| THE CUFF | https://cuffcomplex.com/events |
| THE EAGLE | http://www.seattleeagle.com/Events.html |

IMPACT EVENTS, TRANS NIGHT AT LINDAS, THE MERCURY and DIESEL didn't have an events page I could find, so add their
events by hand. If a page loads its events with JavaScript, the bot may see no events there.

## Settings (`EventBot` in appsettings.json)

| Setting | Default | |
|---|---|---|
| `DailyEnabled` | `false` | Check every events page once a day. Off since Dec 16, 2026: the bot runs only from "Check now". |
| `DailyRunHour` | `7` | Hour of the daily check, Seattle time. |
| `MaxDaysAhead` | `90` | Events further ahead are skipped (about 3 months). Waiting suggestions further ahead expire and are found again once in range. |

In Azure the API sleeps when idle, so a daily check there would use the bot job (`caj-lqc-prod-bot`, now started by
hand only) rather than `DailyEnabled`.

## How it works (for later changes)

- `Services/Bot/EventBot.cs` runs a check. For each location with an `EventsUrl`, `WebPageReader` fetches the page.
  If it's a Squarespace events list, `SquarespaceEvents` parses it directly (times come from each event's Google
  Calendar link, in UTC). If it lists regular nights in sentences, `RegularNights` turns each into a repeating event
  (SourceKey `regular-nights`, no per-event link). If it has schema.org Event data (`<script type="application/ld+json">`),
  `StructuredEvents` reads it (SourceKey `schema-event`, link = the ticket URL). If it links to Partiful events, `PartifulEvents` fetches each
  (up to 40, 300 ms apart) and reads `__NEXT_DATA__` (SourceKey `partiful`, link = the Partiful page). An EventsCalendar.co widget is read from its feed (`EventsCalendarFeed`). Otherwise the check reports
  that the page can't be read. `SuggestionBuilder` saves new events as `EventSuggestions`.
- Claude (AI) reading of other pages and "Paste a post" were removed on Dec 16, 2026.
- `Services/Bot/EventBotScheduler.cs` starts the daily check.
- Tables: `EventSuggestions` (Pending / Approved / Dismissed / Expired), `ProcessedPosts` (no longer used; kept from the AI reader),
  `BotRuns` (history shown in To review). Pending suggestions whose date has passed become Expired at the next check.
- Other admin API: `GET /api/suggestions`, `POST /api/suggestions/{id}/approve` (body = the event form's fields),
  `POST /api/suggestions/{id}/dismiss`, `GET /api/bot/status`, `POST /api/bot/run` `{ "locationId": null | id }`.
