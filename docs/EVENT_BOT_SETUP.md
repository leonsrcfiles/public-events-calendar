# Event bot setup

The admin bar's **To review** button opens the place where found events wait for you. Nothing goes on the
public calendar until you press **Review & add**, and you can edit anything first. **Dismiss** hides a find for good.

Events get there two ways:

1. **Events pages (automatic).** Each location can have an *Events page* (Admin → Locations): a web page that
   lists its upcoming events, like its website's calendar or a ticket page. The bot checks these every day at 7 AM
   (Seattle time) and whenever you press **Check now**.
   - **Squarespace events lists** (like Kremwerk's) are read straight from the page: exact times, room, flyer
     and description, with **no Claude key and no cost**. Each event links to its own page on the venue's site.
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
   - **Other pages** are read by Claude, and only when they've changed since the last check.
2. **Paste a post (by hand).** Instagram can't be read automatically, because most venue accounts are
   age-restricted. Instead, screenshot a flyer or post, open To review, click the paste box and press **Ctrl+V**.
   Add the caption text too if it has details. Then press **Read with Claude**. If it finds one event, the event form
   opens right away. If it finds several (a monthly lineup flyer, say), they're added to the list.

An end more than a day after the start is usually a typo on the venue's site, so it's left off, with a note in
To review saying what the site said. Both skip events that are already on the calendar or waiting for review (same day, similar title). An event you
delete from the calendar can be found again. The daily check also skips events you dismissed before. To get those
back, tick **Include All** next to **Check now** (just for that check; it also re-reads pages that
Claude read before, so it can cost a little on those).

## Categories from keywords

Under **Categories**, each category has a **Keywords** box, for example `drag, drag king, drag queen, queens` for DRAG.
When the bot finds an event, it looks for those words in the event's title and description:

- Matching is by whole word or phrase, in any capitalization. `art` matches "ART walk" but not "party", and
  `trans` doesn't match "transmission". Add plurals and other variations yourself.
- An event has one category, so the **first matching category in the Categories list order** wins.
  Any other matches are listed in the event's notes in To review ("Keywords also match: …").
- With no keyword match, a Kremwerk-style page leaves the category blank. A pasted post keeps the category Claude picked, if any.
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

IMPACT EVENTS, TRANS NIGHT AT LINDAS, THE MERCURY and DIESEL didn't have an events page I could find, so use
**Paste a post** for them. If a page loads its events with JavaScript, the bot may see no events there.
The check details in To review show "0 new events found" each time; then paste that venue's posts instead.

## Claude API key (needed for Paste a post and non-Squarespace pages)

Kremwerk's page works without this; skip it until you want Paste a post.

The calendar's server talks to Claude through the **Claude API**, which is billed separately from a Claude.ai
subscription (Pro/Max). It needs its own key:

1. Go to https://console.anthropic.com, sign in, add a payment method and some credit under **Billing**.
   Setting a monthly spend limit there is a good idea.
2. **API keys → Create key.** Copy it (it starts with `sk-ant-`).
3. From the repo root:

   ```powershell
   dotnet user-secrets set "EventBot:Claude:ApiKey" "sk-ant-..." --project backend/Events.Api
   ```

4. Restart the backend.

**Cost (rough):** a pasted post (a screenshot or two plus caption) costs about 1–3 cents with the default model
(`claude-sonnet-5-5`). An events page costs a few cents each time it changes; a long page like Kremwerk's is
the most. A daily check of unchanged pages costs nothing. For lower cost, set `EventBot:Claude:Model` to
`claude-haiku-5-5` (cheaper, a bit worse at busy flyers).

## Settings (`EventBot` in appsettings.json)

| Setting | Default | |
|---|---|---|
| `DailyEnabled` | `false` | Check every events page once a day. Off since Dec 16, 2026: the bot runs only from "Check now". |
| `DailyRunHour` | `7` | Hour of the daily check, Seattle time. |
| `MaxDaysAhead` | `90` | Events further ahead are skipped (about 3 months). Waiting suggestions further ahead expire and are found again once in range. |
| `MaxImagesPerPage` | `4` | Images from an events page sent to Claude. |
| `Claude:Model` | `claude-sonnet-5-5` | |

In Azure, add the key as the App Service setting `EventBot__Claude__ApiKey` (or use Key Vault).
The daily check runs inside the API, so turn on **Always On** in App Service, or the app may be asleep at 7 AM.

## How it works (for later changes)

- `Services/Bot/EventBot.cs` runs a check. For each location with an `EventsUrl`, `WebPageReader` fetches the page.
  If it's a Squarespace events list, `SquarespaceEvents` parses it directly (times come from each event's Google
  Calendar link, in UTC). If it lists regular nights in sentences, `RegularNights` turns each into a repeating event
  (SourceKey `regular-nights`, no per-event link). If it has schema.org Event data (`<script type="application/ld+json">`),
  `StructuredEvents` reads it (SourceKey `schema-event`, link = the ticket URL). If it links to Partiful events, `PartifulEvents` fetches each
  (up to 40, 300 ms apart) and reads `__NEXT_DATA__` (SourceKey `partiful`, link = the Partiful page). Otherwise the page is turned into text, and if it changed since the last read (`ProcessedPosts`),
  `ClaudeEventReader` reads it. Either way, `SuggestionBuilder` saves new events as `EventSuggestions`.
- `POST /api/suggestions/read` (Paste a post) takes form fields `text`, optional `locationId` and up to 4 `files`.
  The browser shrinks screenshots to 1568px JPEG first. Without a location, Claude names the venue and it's matched to the
  location list.
- `Services/Bot/EventBotScheduler.cs` starts the daily check.
- Tables: `EventSuggestions` (Pending / Approved / Dismissed / Expired), `ProcessedPosts` (page versions already read),
  `BotRuns` (history shown in To review). Pending suggestions whose date has passed become Expired at the next check.
- Other admin API: `GET /api/suggestions`, `POST /api/suggestions/{id}/approve` (body = the event form's fields),
  `POST /api/suggestions/{id}/dismiss`, `GET /api/bot/status`, `POST /api/bot/run` `{ "locationId": null | id }`.
