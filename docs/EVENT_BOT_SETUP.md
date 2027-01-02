# Event bot setup

The admin bar's **To review** button opens the place where found events wait for you. Nothing goes on the
public calendar until you press **Review & add**, and you can edit anything first. **Dismiss** hides a find for good.

The bot reads them from your locations' events pages and Instagram accounts. It has no AI: it only reads the kinds
of pages it has a reader for (below) and captions by simple rules, and costs nothing to run.

**Sources** (Admin → Sources, Dec 30, 2026) are pages that list events at *many* venues. Each event keeps its own
venue, and visitors never see the source in the location filter. A location's *Events page* is only for its own events.
- **Seattle Area Punk Shows** (https://seattleareapunkshows.org/) is a wall of flyers. The date and venue come from
  each flyer's file name and the site's own venue list, and only shows in Seattle are kept. Start times (and most
  band names) are only on the flyer, so shows come in at 9 PM, marked "Time not stated".
- The other kinds of pages below work as sources too, but then events outside Seattle aren't filtered out.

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
   - **Stranger Tickets calendars** (like The Egyptian's 2027 calendar) are read free: title, date, time, ticket link,
     and the description from each show's page. Posters come from the venue's own website when it has them (the
     location's link or events page, and its "coming soon" page), else from the show's page. The venue's own website works as the events page too when
     it links to the calendar (https://www.wflmseattle.com/ does), and then next year's calendar is found by itself.
   - **CC's (Wix)**: https://www.ccsseattle.com/calendar is read from the event data inside the page: exact times, host,
     cover, description and flyer. Other Wix sites only work if they store their events the same way.
   - **Lists that link to a page per event** (like Quality Flea Center's https://qualityfleacenter.com/events) are read
     by opening those pages, when they have event data for search engines. Use the list of all coming events rather
     than a month calendar: the bot only sees what the page shows at first.
   - **EventsCalendar.co calendars** embedded in a page are read from their feed.
   - **Calendar feeds** (Dec 18, 2026): a page that links to a calendar subscription (`webcal://…`, a `.ics` link,
     like Slightly Furry's "Subscribe to our events" Google Calendar) or embeds a Google Calendar is read from that
     feed. The events page can also be the `.ics` link itself. Times are converted to Seattle time; repeating
     entries stay repeating (daily/weekly/monthly; yearly ones are skipped with a note); cancelled entries are
     skipped; all-day entries come in at 9 PM. Changed single dates of a repeating entry aren't picked up, and skipped
     dates are only mentioned in the notes. SourceKey `ics`, read by `Services/Bot/IcsEvents.cs`.
   - **Any other page** shows a note in the check details: "The bot can't read this kind of events page yet." Add
     its events by hand, or ask for a reader for that site (each new reader is a small code change).

2. **Instagram.** Each location can also have an *Instagram* account (Admin → Locations). The bot reads its
   recent posts (the last 25, up to 60 days old) and turns captions that announce a date into suggestions, with
   the post's picture as the flyer and "View the post ↗" in To review. There's no AI: it reads captions by simple
   rules (see "How captions are read" below), so always check the date and time. Only business or creator accounts
   that **aren't age-restricted** can be read: Meta returns nothing for the others, and the check details say so.
   Needs the one-time setup in "Instagram" below.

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

## How captions are read

- **Dates written out** ("Fri Dec 19", "December 19th", "19 Dec", "12/19", "1/24/27"): one event per date (up to 8).
  A date with no year is the next one coming. Prices like "$10/15" and times like "9.30pm" aren't dates.
- With no date, **a regular night** ("every Thursday", "1st & 3rd Fridays"): one repeating event.
- With no date, **"tonight"**, **"tomorrow"** or **one weekday** ("this Saturday"): counted from the day it was posted.
- **Time**: the first time or range ("9pm", "10pm-2am", "11.30am"); none → 9 PM, marked "Time not stated".
- **Title**: the first line that isn't only a date, time or hashtags, without the date and time words, up to its
  first sentence. **Description**: the caption without its trailing hashtags.
- **Posts with none of these** (the date is often only on the flyer) still come in if they're from the last 14 days,
  dated today as a placeholder and marked "No date in the caption": set the date from the flyer, or dismiss it. These
  wait in To review for up to 30 days. Older undated posts are skipped. Past dates are skipped.
- **Each post is read once**: the bot remembers posts it has read (`ProcessedPosts`, key `ig:<post id>`), so a
  dismissed post doesn't come back. Tick **Include All** with Check now to read them all again.
- **Link**: the event's link is the Instagram post; if the venue's own events page lists the event later, its own
  page replaces the post link. The same event found again
  (same day, similar title) isn't suggested twice, including when the venue's own events page lists it too.

## Instagram (one-time setup)

Meta only lets an app read other accounts' posts through **your own** Instagram professional account, linked to
a Facebook Page, with an access token. All free. Do these once:

1. **Instagram professional account for the calendar.** In the Instagram app: Settings → *Account type and tools*
   → *Switch to professional account* (Creator or Business). Any account you own works.
2. **Facebook Page** for the calendar (facebook.com → Pages → Create), then link the Instagram account to it
   (Page settings → *Linked accounts* → Instagram, or Instagram's *Accounts Center*).
3. **Business portfolio** at https://business.facebook.com (create one if you don't have it) that owns the Page
   and the Instagram account (Settings → *Accounts* → Pages / Instagram accounts → Add).
4. **App** at https://developers.facebook.com → *My Apps* → *Create app*. Pick the *Business* type (or the
   "Other" use case, then Business) and connect it to the business portfolio. In the app, add the **Instagram**
   product and choose *API setup with Facebook login*. The app can stay in Development mode: only you use it.
5. **System user and token** (a token that never expires). In Business settings → *Users* → *System users* → *Add*
   (an admin system user). *Assign assets*: the app (full control), the Page and the Instagram account. Then
   *Generate new token*: pick the app, expiry **Never**, and these permissions: `instagram_basic`,
   `instagram_manage_insights`, `pages_read_engagement`, `pages_show_list` and **`ads_read`** (Meta requires
   `ads_read` when the Page role comes through a business portfolio, as a system user's does; without it Instagram
   answers "(#10) Application does not have permission"). The app needs these permissions first: in the app's
   *Use cases*, customize "Manage messaging & content on Instagram" → *API setup with Facebook login* and add the
   first four, and add the "Create & manage ads with Marketing API" use case for `ads_read` (read-only; no ads are
   made). Check the token at https://developers.facebook.com/tools/debug/accesstoken (Scopes should list all five).
   Copy the token. Don't paste it in chats or files in the repo.
6. **Give the token to the calendar.**
   - Azure: GitHub repo → Settings → Environments → **prod** → add the secret `INSTAGRAM_ACCESS_TOKEN`, then
     Actions → Deploy → *Run workflow*.
   - Locally: `dotnet user-secrets set "EventBot:Instagram:AccessToken" "<token>" --project backend/Events.Api`
7. **Fill in accounts** under Locations → *Instagram (bot)*. Locations whose link was an Instagram profile were
   filled in from it automatically. Press **Check now**: each account gets a line in the check details, e.g.
   "PONY (Instagram @ponyseattle): 25 recent posts read, 4 with a date, 3 new", or a note that it couldn't be read
   (age-restricted, personal account…). Clear the box for accounts that can't be read.

**If the system user token gets "(#10) Application does not have permission"** for Business Discovery (Dec 2026:
it did for Leon even with all five scopes), use a **Page token** instead, which also never expires: in Graph API
Explorer, get a User token with the five permissions; in the Access Token Debugger, *Extend Access Token* (60 days);
back in Explorer, run `me/accounts` with that token and copy the Page's `access_token`. The Debugger should show
Type: Page, Expires: Never. The bot accepts either kind (with a Page token it reads the Page's linked account).

If the token stops working (revoked, password change…), checks say "The Instagram token was refused": make a new one
(step 5) and replace the secret.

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

## Classes (The Vera Project)

The bot reads https://app.opendate.io/v/the-vera-project-3469/classes by opening each class's own page. Add
"The Vera Project" under Locations, then add that address under **Sources** (rather than as the location's events page):
a source has its own automatic categories and an **Add all** button. Each date stays its own event with its own sign-up
link, even when the same class is held every month. Sold-out classes come in too, with a note.

## Settings (`EventBot` in appsettings.json)

| Setting | Default | |
|---|---|---|
| `DailyEnabled` | `false` | Check every events page once a day. Off since Dec 16, 2026: the bot runs only from "Check now". |
| `DailyRunHour` | `7` | Hour of the daily check, Seattle time. |
| `Instagram:AccessToken` | (empty) | Meta token; empty = Instagram off. Secret. |
| `Instagram:PostsPerAccount` | `25` | Recent posts read per account each check. |
| `Instagram:MaxPostAgeDays` | `60` | Older posts are skipped. |
| `MaxDaysAhead` | `90` | Events further ahead are skipped (about 3 months). Waiting suggestions further ahead expire and are found again once in range. |

In Azure the API sleeps when idle, so a daily check there would use the bot job (`caj-lqc-prod-bot`, now started by
hand only) rather than `DailyEnabled`.

## How it works (for later changes)

- `Services/Bot/EventBot.cs` runs a check. For each location with an `EventsUrl`, `WebPageReader` fetches the page.
  If it's a Squarespace events list, `SquarespaceEvents` parses it directly (times come from each event's Google
  Calendar link, in UTC). If it lists regular nights in sentences, `RegularNights` turns each into a repeating event
  (SourceKey `regular-nights`, no per-event link). If it has schema.org Event data (`<script type="application/ld+json">`),
  `StructuredEvents` reads it (SourceKey `schema-event`, link = the ticket URL). If it links to Partiful events, `PartifulEvents` fetches each
  (up to 40, 300 ms apart) and reads `__NEXT_DATA__` (SourceKey `partiful`, link = the Partiful page). A list linking to its own
  `/event(s)/…` or `/class(es)/…` pages (`EventPageLinks`, up to 60) has each page's Event or Course data read. An EventsCalendar.co widget is read from its feed (`EventsCalendarFeed`). Otherwise the check reports
  that the page can't be read. `SuggestionBuilder` saves new events as `EventSuggestions`.
- Claude (AI) reading of other pages and "Paste a post" were removed on Dec 16, 2026.
- Instagram: `InstagramClient` calls Business Discovery (`GET /{own-ig-id}?fields=business_discovery.username(x){media…}`,
  Graph API `EventBot:Instagram:ApiVersion`, default v25.0) with `EventBot:Instagram:AccessToken`; the own account id
  comes from `me/accounts` unless `EventBot:Instagram:UserId` is set. `CaptionReader` turns captions into events
  (SourceKey `instagram`, SourceUrl = the post, no event link, so duplicates go by title and date). Token/permission
  errors stop Instagram for that check; other errors are per account. `Locations.Instagram` is added to older
  databases (SQLite and Azure SQL) by `Data/InstagramColumnSetup.cs`, filled from Instagram profile links.
- `Services/Bot/EventBotScheduler.cs` starts the daily check.
- Tables: `EventSuggestions` (Pending / Approved / Dismissed / Expired), `ProcessedPosts` (no longer used; kept from the AI reader),
  `BotRuns` (history shown in To review). Pending suggestions whose date has passed become Expired at the next check.
- Other admin API: `GET /api/suggestions`, `POST /api/suggestions/{id}/approve` (body = the event form's fields),
  `POST /api/suggestions/{id}/dismiss`, `GET /api/bot/status`, `POST /api/bot/run` `{ "locationId": null | id }`.
