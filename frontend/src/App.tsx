import { useEffect, useMemo, useRef, useState, useSyncExternalStore, type MouseEvent } from 'react';
import FullCalendar, { type CalendarRef, type DateClickInfo, type EventClickInfo } from '@fullcalendar/react';
import classicThemePlugin from '@fullcalendar/react/themes/classic';
import dayGridPlugin from '@fullcalendar/react/daygrid';
import listPlugin from '@fullcalendar/react/list';
import interactionPlugin from '@fullcalendar/react/interaction';
import '@fullcalendar/react/skeleton.css';
import '@fullcalendar/react/themes/classic/theme.css';
import '@fullcalendar/react/themes/classic/palette.css';
import { eventsApi, imageSrc, preloadImage, type CalendarEvent, type EventInputData } from './api/events';
import { shapeOf, type ImageShape } from './imageShape';
import { useAdmin } from './auth/adminContext';
import { isAdminAddress } from './launch';
import { botApi, suggestionsApi, type Suggestion } from './api/bot';
import { categoriesApi, type Category } from './api/categories';
import { isWebUrl, locationsApi, sameLocation, type Location } from './api/locations';
import {
  categoriesOf,
  categoryBackground,
  groupCategories,
  normalizeCategory,
  readableTextColor,
  type CategoryColors,
} from './categories';
import { CategoryManager } from './components/CategoryManager';
import { ContactPage } from './components/ContactPage';
import { Dialog } from './components/Dialog';
import { EventForm, type DayEvent } from './components/EventForm';
import { LocationManager } from './components/LocationManager';
import { LocationFilter, pickedNames, type PlaceGroup } from './components/LocationFilter';
import { EventCategoriesEditor } from './components/EventCategoriesEditor';
import { SourceManager } from './components/SourceManager';
import { TaglineManager } from './components/TaglineManager';
import { taglinesApi, type Tagline } from './api/taglines';
import { pickTagline, rememberedTagline } from './taglines';
import { ReviewQueue } from './components/ReviewQueue';
import { Hero } from './components/Hero';
import { addDays, describeRecurrence, formatDay, occurrencesOf, seattleToday } from './recurrence';
import { moonPhases, type MoonEvent } from './moon';
import { seasonStarts, signAt, type SeasonStart } from './zodiac';
import './App.css';

const ALL = 'All events';

// One date of an event as shown on the calendar: a one-off event, or one date of a repeating one
// (start/end moved to that date). `series` is the stored event; `key` is unique per date.
type Shown = CalendarEvent & { key: string; date: string; series: CalendarEvent };

// Each date of these events from `from` to `to` (YYYY-MM-DD, inclusive).
function expand(list: CalendarEvent[], from: string, to: string): Shown[] {
  return list.flatMap((e) =>
    occurrencesOf(e, from, to).map((o) => ({
      ...e,
      start: o.start,
      end: o.end,
      date: o.date,
      key: e.recurrence ? `${e.id}::${o.date}` : e.id,
      series: e,
    })),
  );
}

// An event's first date, to show it after saving.
const firstShown = (e: CalendarEvent): Shown | null => expand([e], e.start.slice(0, 10), addDays(e.start, 800))[0] ?? null;

// Shown instead of a start time that isn't known.
const unknownTime = (event: CalendarEvent) => (event.image ? 'See flyer for time' : 'Time TBA');

// suggestion: the form is adding an event the bot found. detach: changing one date of a repeating event.
type FormState = { event: CalendarEvent | null; initialDate?: string; suggestion?: Suggestion; detach?: Shown } | null;

type Page = 'calendar' | 'contact';
// The page title from index.html, for the calendar.
const CALENDAR_TITLE = document.title;
const HAS_EVENT_PAGES = import.meta.env.PROD && import.meta.env.VITE_COMING_SOON !== 'true';
const CONTACT_HASH = '#/contact';
const pageFromHash = (): Page => (window.location.hash === CONTACT_HASH ? 'contact' : 'calendar');

// The list view: 7 days at a time. The first page is today and the six days after it, and the arrows go on from there
// (see `views` on the calendar).
const LIST_VIEW = 'listNext7';
const LIST_DAYS = 7;

// Flyers are fetched a little early: when the mouse rests on an event (this many ms), and for the first few events of a
// day opened in the list.
const HOVER_MS = 60;
const DAY_FLYERS = 6;

// The days an event is listed under: its own, and later ones it runs into past 6am (like nextDayThreshold on the calendar).
function listedDays(e: Shown): string[] {
  const start = e.start.slice(0, 10);
  const days = [start];
  if (!e.end) return days;
  const endDay = e.end.slice(0, 10);
  const last = e.end.slice(11, 16) >= '06:00' ? endDay : addDays(endDay, -1);
  for (let d = addDays(start, 1); d <= last && days.length < LIST_DAYS * 2; d = addDays(d, 1)) days.push(d);
  return days;
}

// A calendar Date as YYYY-MM-DD in local time (FullCalendar gives local midnights).
const toDateString = (d: Date) =>
  `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;

// The first day of the list page that has `date` on it, counting in weeks from today (never before today).
function listWeekStart(date: string, today: string): string {
  const days = Math.round((Date.parse(date) - Date.parse(today)) / 86_400_000);
  return addDays(today, Math.max(0, Math.floor(days / LIST_DAYS)) * LIST_DAYS);
}

// Phones: the calendar runs edge to edge with small wrapping titles, so the month can be read (see App.css).
const PHONE_QUERY = '(max-width: 600px)';
const isPhoneNow = () => window.matchMedia(PHONE_QUERY).matches;
function usePhone() {
  return useSyncExternalStore((onChange) => {
    const query = window.matchMedia(PHONE_QUERY);
    query.addEventListener('change', onChange);
    return () => query.removeEventListener('change', onChange);
  }, isPhoneNow);
}

const moonTime = new Intl.DateTimeFormat('en-US', { timeZone: 'America/Los_Angeles', hour: 'numeric', minute: '2-digit' });

// A small full (bright, glowing) or new (dark, outlined) moon in a day's top corner.
function MoonIcon({ moon }: { moon: MoonEvent }) {
  const label = `${moon.phase === 'full' ? 'Full moon' : 'New moon'} at ${moonTime.format(moon.time)}`;
  return (
    <span className={`moon moon-${moon.phase}`} title={label} role="img" aria-label={label}>
      <svg viewBox="0 0 12 12" aria-hidden="true">
        <circle cx="6" cy="6" r="5" />
      </svg>
    </span>
  );
}

const seasonDay = new Intl.DateTimeFormat('en-US', { timeZone: 'America/Los_Angeles', month: 'short', day: 'numeric' });

// The sign whose season starts that day, as its symbol (like the moons, in a day's top corner).
function SeasonIcon({ start }: { start: SeasonStart }) {
  const label = `${start.sign.name} season begins at ${moonTime.format(start.time)}`;
  return (
    <span className="season-icon" title={label} role="img" aria-label={label}>
      {start.sign.glyph}
    </span>
  );
}

// "♐ Sagittarius season" for right now, with when the next one starts in its tooltip.
function CurrentSeason() {
  const now = new Date();
  const sign = signAt(now);
  const next = [...seasonStarts(seattleToday(), addDays(seattleToday(), 33)).values()].find((s) => s.time > now);
  const label = next
    ? `${sign.name} season, until ${next.sign.name} season begins ${seasonDay.format(next.time)} at ${moonTime.format(next.time)}`
    : `${sign.name} season`;
  return (
    <span className="current-season" title={label}>
      <span className="season-icon" aria-hidden="true">
        {sign.glyph}
      </span>
      {sign.name} season
    </span>
  );
}

function App() {
  const admin = useAdmin();
  const [events, setEvents] = useState<CalendarEvent[]>([]);
  const [categories, setCategories] = useState<Category[]>([]);
  const [managingCategories, setManagingCategories] = useState(false);
  const [locations, setLocations] = useState<Location[]>([]);
  const [managingLocations, setManagingLocations] = useState(false);
  const [managingSources, setManagingSources] = useState(false);
  // Taglines (admin list) and the one this visitor sees: kept for the session and the day (see taglines.ts).
  const [taglines, setTaglines] = useState<Tagline[]>([]);
  const [managingTaglines, setManagingTaglines] = useState(false);
  const [tagline, setTagline] = useState<string | null>(() => rememberedTagline(seattleToday()));
  // Events the bot found: the review panel, and how many are waiting (for the top bar).
  const [reviewing, setReviewing] = useState(false);
  const [pendingCount, setPendingCount] = useState(0);
  const [loadError, setLoadError] = useState<string | null>(null);
  // Categories picked in the filter column; none picked = all events.
  const [selectedCategories, setSelectedCategories] = useState<string[]>([]);
  // Places picked in the location filter (picking a neighborhood picks all of its places); none = all of them.
  const [selectedLocations, setSelectedLocations] = useState<string[]>([]);
  // Phones and tablets: the filters sit above the calendar, folded away until asked for (wide screens always show them).
  const [filtersOpen, setFiltersOpen] = useState(false);
  const [selectedEvent, setSelectedEvent] = useState<Shown | null>(null);
  // The popup's event (its key) whose categories an admin is changing.
  const [editingCategories, setEditingCategories] = useState<string | null>(null);
  // Current calendar view, so the list view can be sized to match the month grid.
  const isPhone = usePhone();
  const calendarRef = useRef<CalendarRef>(null);
  // Every visitor starts on the month grid (phones too); viewType is the view shown now.
  const startView = 'dayGridMonth';
  const [viewType, setViewType] = useState<string>(startView);
  // Dates the calendar shows (YYYY-MM-DD, end exclusive), so repeating events are expanded only there.
  const [range, setRange] = useState(() => {
    const today = seattleToday();
    return { from: addDays(today.slice(0, 8) + '01', -7), to: addDays(today.slice(0, 8) + '01', 45) };
  });
  const isListView = viewType.startsWith('list');
  // Days of the list whose events are showing. They all start folded: just the day and how many events it has.
  const [openDays, setOpenDays] = useState<string[]>([]);
  // Shape of the popup image, remembered per image name (so a new event starts fresh).
  const [zoomedImage, setZoomedImage] = useState<string | null>(null);
  const [imageShape, setImageShape] = useState<{ image: string; shape: ImageShape } | null>(null);

  const [form, setForm] = useState<FormState>(null);
  const [actionError, setActionError] = useState<string | null>(null);
  const [page, setPage] = useState<Page>(pageFromHash);
  // The sign-in button shows only at the admin address (see launch.ts).
  const [atAdminAddress, setAtAdminAddress] = useState(isAdminAddress);

  // Simple hash routing: #/contact shows the contact page, anything else the calendar.
  useEffect(() => {
    const onHashChange = () => {
      setPage(pageFromHash());
      setAtAdminAddress(isAdminAddress());
    };
    window.addEventListener('hashchange', onHashChange);
    return () => window.removeEventListener('hashchange', onHashChange);
  }, []);

  useEffect(() => {
    document.title = page === 'contact' ? 'Contact – Leons Queer Calendar' : CALENDAR_TITLE;
  }, [page]);

  // After switching pages, jump to the requested section (e.g. #calendar) or the top.
  useEffect(() => {
    const hash = window.location.hash;
    const target = page === 'calendar' && hash.length > 1 ? document.getElementById(hash.slice(1)) : null;
    if (target) target.scrollIntoView();
    else window.scrollTo(0, 0);
  }, [page]);

  useEffect(() => {
    let cancelled = false;
    // Categories only drive the filter bar, so the calendar still works if they fail to load.
    categoriesApi
      .list()
      .then((data) => {
        if (!cancelled) setCategories(data);
      })
      .catch(() => {});
    // The tagline under the title: this session's pick, or the original one if the list can't load.
    taglinesApi
      .list()
      .then((data) => {
        if (cancelled) return;
        setTaglines(data);
        setTagline(pickTagline(data.map((t) => t.text), seattleToday()));
      })
      .catch(() => {
        if (!cancelled) setTagline((current) => current ?? pickTagline([], seattleToday()));
      });
    // Locations add links and fill the event form's list; events still show their location without them.
    locationsApi
      .list()
      .then((data) => {
        if (!cancelled) setLocations(data);
      })
      .catch(() => {});
    eventsApi
      .list()
      .then((data) => {
        if (!cancelled) setEvents(data);
      })
      .catch(() => {
        if (!cancelled) setLoadError("Couldn't load events. Please try again later.");
      });
    return () => {
      cancelled = true;
    };
  }, []);

  // Admins see how many events the bot found are waiting for review.
  const { isAdmin, getAccessToken } = admin;
  useEffect(() => {
    if (!isAdmin) return;
    let cancelled = false;
    getAccessToken()
      .then((token) => botApi.status(token))
      .then((status) => {
        if (!cancelled) setPendingCount(status.pending);
      })
      .catch(() => {});
    return () => {
      cancelled = true;
    };
  }, [isAdmin, getAccessToken]);

  // The filter bar shows exactly the managed categories, in the order set in the admin portal.
  const categoryNames = useMemo(() => categories.map((c) => c.name), [categories]);
  // The same categories under their group headings (set in the admin portal); no groups = one plain list.
  const categoryGroups = useMemo(() => groupCategories(categories), [categories]);
  const hasGroups = categoryGroups.some((g) => g.name);
  // Events are painted with their category's color (or gradient); events without a listed
  // category keep their own color.
  const categoryByName = useMemo(() => new Map(categories.map((c) => [c.name, c])), [categories]);
  const eventColors = (event: CalendarEvent): CategoryColors =>
    categoryByName.get(normalizeCategory(event.category)) ?? { color: event.color };

  // One tag per category of an event, color category first (event popup and list view).
  const categoryTags = (event: CalendarEvent) =>
    categoriesOf(event).map((name, i) => {
      // The color category may be unlisted (then it uses the event's own color); others need a listed fill.
      const fill = i === 0 ? eventColors(event) : categoryByName.get(name);
      return (
        <span
          key={name}
          className="modal-category"
          style={fill ? { background: categoryBackground(fill), color: readableTextColor(fill) } : undefined}
        >
          {name}
        </span>
      );
    });

  // The calendar's events on one date (repeating ones included), for the list beside the event form.
  const eventsOn = (date: string): DayEvent[] =>
    expand(events, date, date)
      .sort((a, b) => a.start.localeCompare(b.start))
      .map((e) => ({
        key: e.key,
        id: e.id,
        title: e.title,
        start: e.start,
        end: e.end,
        timeUnknown: e.timeUnknown,
        location: e.location ?? '',
        fill: categoryBackground(eventColors(e)),
      }));

  // New and full moons on the dates shown (worked out in the browser: see moon.ts).
  const moons = useMemo(() => moonPhases(addDays(range.from, -7), addDays(range.to, 7)), [range]);
  const seasons = useMemo(() => seasonStarts(addDays(range.from, -7), addDays(range.to, 7)), [range]);

  // FullCalendar only takes a solid event color, so gradients are layered on with one class per category.
  const gradientCss = useMemo(
    () =>
      categories
        .filter((c) => c.gradientColor)
        .map((c) => `.cat-fill-${c.id} { background-image: ${categoryBackground(c)}; }`)
        .join('\n'),
    [categories],
  );

  // Picked categories that still exist (a renamed or deleted one drops out).
  const activeCategories = useMemo(
    () => selectedCategories.filter((name) => categoryNames.includes(name)),
    [selectedCategories, categoryNames],
  );

  // "All events" clears the picks; a category button turns that category on or off.
  function toggleCategory(name: string) {
    if (name === ALL) setSelectedCategories([]);
    else
      setSelectedCategories((current) =>
        current.includes(name) ? current.filter((n) => n !== name) : [...current, name],
      );
  }

  // A group heading picks every category in the group, or, when they're all picked already, unpicks them.
  function toggleGroup(names: string[]) {
    setSelectedCategories((current) =>
      names.every((n) => current.includes(n))
        ? current.filter((n) => !names.includes(n))
        : [...current, ...names.filter((n) => !current.includes(n))],
    );
  }

  // Location filter choices: the listed locations (by name), plus any other location an event uses.
  const locationNames = useMemo(() => {
    const names = locations.map((l) => l.name);
    for (const event of events) {
      const name = event.location?.trim();
      if (name && !names.some((n) => sameLocation(n, name))) names.push(name);
    }
    return names.sort((a, b) => a.localeCompare(b, undefined, { sensitivity: 'base' }));
  }, [locations, events]);

  // The same places by neighborhood (by name), the ones without a neighborhood last.
  const placeGroups = useMemo(() => {
    const groups = new Map<string, string[]>();
    for (const name of locationNames) {
      const hood = locations.find((l) => sameLocation(l.name, name))?.neighborhood?.trim() ?? '';
      groups.set(hood, [...(groups.get(hood) ?? []), name]);
    }
    return [...groups]
      .map(([name, places]): PlaceGroup => ({ name, places }))
      .sort((a, b) => Number(!a.name) - Number(!b.name) || a.name.localeCompare(b.name));
  }, [locationNames, locations]);

  // Picked places that still exist (a renamed or deleted one drops out).
  const activeLocations = useMemo(
    () => selectedLocations.filter((name) => locationNames.includes(name)),
    [selectedLocations, locationNames],
  );

  const filterCount = activeCategories.length + pickedNames(placeGroups, activeLocations).length;

  const filteredEvents = useMemo(
    () =>
      events.filter(
        (event) =>
          // An event shows when it has any of the picked categories.
          (activeCategories.length === 0 || categoriesOf(event).some((name) => activeCategories.includes(name))) &&
          // …and is at any of the picked places.
          (activeLocations.length === 0 || activeLocations.some((name) => sameLocation(event.location ?? '', name))),
      ),
    [events, activeCategories, activeLocations],
  );

  // After an admin edits categories, events may have been renamed/moved too, so reload both.
  async function reloadCategoriesAndEvents() {
    const [nextCategories, nextEvents] = await Promise.all([categoriesApi.list(), eventsApi.list()]);
    setCategories(nextCategories);
    setEvents(nextEvents);
  }

  // After an admin edits locations, events may have been renamed/moved too, so reload both.
  async function reloadLocationsAndEvents() {
    const [nextLocations, nextEvents] = await Promise.all([locationsApi.list(), eventsApi.list()]);
    setLocations(nextLocations);
    setEvents(nextEvents);
  }

  // The listed location for an event (for its link), if there is one.
  const locationOf = (event: CalendarEvent) =>
    event.location ? locations.find((l) => sameLocation(l.name, event.location)) : undefined;

  // Repeating events appear once per date. A week before the range catches overnight/multi-day events.
  const shownEvents = useMemo(() => expand(filteredEvents, addDays(range.from, -7), range.to), [filteredEvents, range]);

  // How many events each day of the list has, for its heading.
  const dayCounts = useMemo(() => {
    const counts = new Map<string, number>();
    for (const day of shownEvents.flatMap(listedDays)) counts.set(day, (counts.get(day) ?? 0) + 1);
    return counts;
  }, [shownEvents]);

  const today = seattleToday();
  // On the month grid, visitors can look back through the whole of last month; admins can go further back to fix old events.
  const firstOfLastMonth = addDays(today.slice(0, 8) + '01', -1).slice(0, 8) + '01';
  const validRange = admin.isAdmin ? undefined : { start: firstOfLastMonth };

  const hoverTimer = useRef<number | undefined>(undefined);
  function preloadOnHover(image: string) {
    window.clearTimeout(hoverTimer.current);
    hoverTimer.current = window.setTimeout(() => preloadImage(image), HOVER_MS);
  }

  function preloadDay(day: string) {
    shownEvents
      .filter((e) => listedDays(e).includes(day))
      .sort((a, b) => a.start.localeCompare(b.start))
      .slice(0, DAY_FLYERS)
      .forEach((e) => preloadImage(e.image));
  }

  function handleEventClick(info: EventClickInfo) {
    const event = shownEvents.find((item) => item.key === info.event.id);
    if (!event) return;
    setEditingCategories(null);
    setSelectedEvent(event);
  }

  function handleDateClick(info: DateClickInfo) {
    const date = info.dateStr.slice(0, 10);
    if (admin.isAdmin) setForm({ event: null, initialDate: date });
    else if (isPhone && date >= today) showDayInList(date);
  }

  // Pressing anywhere on a day's heading in the list opens or folds that day.
  function handleListClick(e: MouseEvent<HTMLDivElement>) {
    const day = (e.target as HTMLElement).closest<HTMLElement>('.cal-list-head')?.dataset.date;
    if (!day) return;
    if (!openDays.includes(day)) preloadDay(day);
    setOpenDays((current) => (current.includes(day) ? current.filter((d) => d !== day) : [...current, day]));
  }

  // Phones: a tapped day of the month grid (not an event) opens the list at that day (or the next day with events).
  // Tapping a day that's already past does nothing.
  function showDayInList(date: string) {
    const api = calendarRef.current?.getApi();
    if (!api) return;
    api.changeView(LIST_VIEW, listWeekStart(date, today));
    window.setTimeout(() => {
      const days = [...document.querySelectorAll<HTMLElement>('.calendar-panel .is-list [data-date]')];
      const day = days.find((d) => (d.dataset.date ?? '') >= date) ?? days[days.length - 1];
      const shown = day?.dataset.date;
      if (shown) {
        preloadDay(shown);
        setOpenDays((current) => (current.includes(shown) ? current : [...current, shown]));
      }
      day?.scrollIntoView({ behavior: 'smooth', block: 'start' });
    }, 60);
  }

  // "Delete" in the form of a found event: dismisses it (the bot won't suggest it again) and goes back to the list.
  async function deleteSuggestion(s: Suggestion) {
    const what = s.title ? `“${s.title}”` : 'this found event';
    if (!window.confirm(`Delete ${what}? It leaves the review list, and the bot won’t suggest it again.`)) return;
    await suggestionsApi.dismiss(s.id, await admin.getAccessToken());
    setPendingCount((n) => Math.max(0, n - 1));
    setForm(null);
    setReviewing(true);
  }

  // The event form, filled in from an event the bot found.
  function draftFrom(s: Suggestion): EventInputData {
    // The bot's pick first (it colors the event), then the ones its source adds.
    const names = [s.category, ...(s.sourceCategories ?? [])].map(normalizeCategory).filter((n) => categoryByName.has(n));
    const category = categoryByName.get(names[0] ?? '');
    return {
      title: s.title,
      description: s.description,
      location: s.location,
      category: category?.name ?? '',
      categories: [...new Set(names)],
      image: s.image,
      link: s.eventLink ?? '',
      start: s.start,
      end: s.end,
      timeUnknown: s.timeUnknown ?? false,
      color: category?.color ?? '#ffffff',
      recurrence: s.recurrence ?? '',
      excludedDates: [],
    };
  }

  async function handleSave(data: EventInputData) {
    const token = await admin.getAccessToken();
    const suggestion = form?.suggestion;
    if (suggestion) {
      const added = await suggestionsApi.approve(suggestion.id, data, token);
      setEvents((current) => [...current, added]);
      setForm(null);
      setReviewing(true); // back to the list for the next one
      return;
    }
    const detach = form?.detach;
    if (detach) {
      const result = await eventsApi.detachDate(detach.series.id, detach.date, data, token);
      setEvents((current) => [
        ...current.filter((e) => e.id !== detach.series.id),
        ...(result.series ? [result.series] : []),
        result.event,
      ]);
      setForm(null);
      setSelectedEvent(firstShown(result.event));
      return;
    }
    const editing = form?.event;
    const saved = editing
      ? await eventsApi.update(editing.id, data, token)
      : await eventsApi.create(data, token);

    setEvents((current) =>
      editing ? current.map((e) => (e.id === saved.id ? saved : e)) : [...current, saved],
    );
    setForm(null);
    setSelectedEvent(firstShown(saved));
  }

  async function handleDelete(event: Shown) {
    const question = event.series.recurrence
      ? `Delete "${event.title}" and all its dates? This can't be undone. (To drop just ${formatDay(event.date)}, use "Skip this date".)`
      : `Delete "${event.title}"? This can't be undone.`;
    if (!window.confirm(question)) return;
    setActionError(null);
    try {
      await eventsApi.remove(event.series.id, await admin.getAccessToken());
      setEvents((current) => current.filter((e) => e.id !== event.series.id));
      setSelectedEvent(null);
    } catch (err) {
      setActionError(err instanceof Error ? err.message : 'Delete failed.');
    }
  }

  // Categories changed in the popup (color category first). A repeating event has one list for all its dates.
  async function saveCategories(event: Shown, names: string[]) {
    const color = categoryByName.get(names[0] ?? '')?.color ?? event.series.color;
    const saved = await eventsApi.update(
      event.series.id,
      { ...event.series, category: names[0] ?? '', categories: names, color },
      await admin.getAccessToken(),
    );
    setEvents((current) => current.map((e) => (e.id === saved.id ? saved : e)));
    const { category, categories: list } = saved;
    // Unless another event was opened (or the popup closed) meanwhile.
    setSelectedEvent((open) => (open?.key === event.key ? { ...open, category, categories: list, color: saved.color, series: saved } : open));
    setEditingCategories(null);
  }

  // Repeating event: leave out the date that's open in the popup.
  async function handleSkip(event: Shown) {
    if (!window.confirm(`Skip "${event.title}" on ${formatDay(event.date)}? The other dates stay. You can bring it back in "Edit all dates".`)) return;
    setActionError(null);
    try {
      const updated = await eventsApi.skipDate(event.series.id, event.date, await admin.getAccessToken());
      setEvents((current) => current.map((e) => (e.id === updated.id ? updated : e)));
      setSelectedEvent(null);
    } catch (err) {
      setActionError(err instanceof Error ? err.message : "Couldn't skip that date.");
    }
  }

  async function handleSignIn() {
    setActionError(null);
    try {
      await admin.signIn();
    } catch (err) {
      setActionError(err instanceof Error ? err.message : 'Sign-in failed.');
    }
  }

  function formatEventDate(date: string) {
    return new Date(date).toLocaleDateString('en-US', {
      weekday: 'short',
      month: 'short',
      day: 'numeric',
      hour: 'numeric',
      minute: '2-digit',
    });
  }

  // What screen readers say for an event on the calendar, in place of the shortened text people see ("9p").
  function spokenEvent(e: Shown) {
    const when = e.timeUnknown ? `${formatDay(e.start.slice(0, 10))}, ${unknownTime(e)}` : formatEventDate(e.start);
    return [e.title, when, e.location, categoriesOf(e).join(', ')].filter(Boolean).join('. ');
  }

  // One filter button: "All events", or a category filled with its color like the tag in the event popup.
  function categoryButton(category: string) {
    const cat = categoryByName.get(category);
    const active = category === ALL ? activeCategories.length === 0 : activeCategories.includes(category);
    return (
      <button
        key={category}
        className={`category-button ${cat ? 'is-colored' : category === ALL ? 'is-rainbow' : ''} ${active ? 'active' : ''}`}
        aria-pressed={active}
        // Longhands, not the `background` shorthand, so the CSS background-origin fix still applies.
        style={
          cat
            ? {
                backgroundColor: cat.color,
                backgroundImage: cat.gradientColor ? categoryBackground(cat) : 'none',
                color: readableTextColor(cat),
              }
            : undefined
        }
        onClick={() => toggleCategory(category)}
      >
        {category}
      </button>
    );
  }

  return (
    <div className="app">
      {/* The first Tab press: past the menu and all the filters. Shows only while it has the keyboard focus. */}
      <a
        className="skip-link"
        href="#main-start"
        onClick={(e) => {
          e.preventDefault();
          document.getElementById('main-start')?.focus();
        }}
      >
        {page === 'contact' ? 'Skip to the contact form' : 'Skip to the calendar'}
      </a>

      <header className={`topbar ${admin.isAdmin ? 'is-admin' : ''}`}>
        <a href="/" className="brand">
          <span className="brand-mark" aria-hidden="true">✦</span>
          <span>LEONS QUEER CALENDAR</span>
          <span className="brand-mark" aria-hidden="true">✦</span>
        </a>

        <nav className="top-nav">
          <a href="#calendar" aria-current={page === 'calendar' ? 'page' : undefined}>
            Calendar
          </a>
          <a href={CONTACT_HASH} aria-current={page === 'contact' ? 'page' : undefined}>
            Contact
          </a>
        </nav>

        <div className="topbar-actions">
          {admin.isAdmin && (
            <>
              {/* Their own line under the tabs when the bar is too narrow for everything (see .is-admin in App.css). */}
              <div className="admin-links">
                <button className="link-button" onClick={() => setManagingCategories(true)}>
                  Categories
                </button>
                <button className="link-button" onClick={() => setManagingTaglines(true)}>
                  Taglines
                </button>
                <button className="link-button" onClick={() => setManagingLocations(true)}>
                  Locations
                </button>
                <button className="link-button" onClick={() => setManagingSources(true)}>
                  Sources
                </button>
                <button className="link-button" onClick={() => setReviewing(true)}>
                  To review{pendingCount > 0 && <span className="review-count">{pendingCount}</span>}
                </button>
              </div>
              <button className="small-button" onClick={() => setForm({ event: null })}>
                + Add event
              </button>
            </>
          )}
          {atAdminAddress && admin.enabled && !admin.account && (
            <button className="link-button" onClick={handleSignIn}>
              Admin<span className="hide-on-phone"> sign in</span>
            </button>
          )}
          {admin.account && (
            <button className="link-button" onClick={() => void admin.signOut()}>
              Sign out
            </button>
          )}
          {!admin.account && (
            <a className="public-label" href="https://en.wikipedia.org/wiki/Seattle" target="_blank" rel="noopener noreferrer">
              Seattle
            </a>
          )}
        </div>
      </header>

      <Hero tagline={tagline} />

      {page === 'contact' && (
        <main className="main-content" id="main-start" tabIndex={-1}>
          <ContactPage />
        </main>
      )}

      {page === 'calendar' && admin.account && !admin.isAdmin && (
        <p className="admin-banner warning">
          You're signed in as {admin.account.username}, but this account isn't an event admin.
        </p>
      )}
      {page === 'calendar' && admin.isAdmin && (
        <p className="admin-banner">
          Admin mode: click a date to add an event, or click an event to edit it.
        </p>
      )}
      {actionError && <p className="admin-banner warning" role="alert">{actionError}</p>}

      {gradientCss && <style>{gradientCss}</style>}

      {page === 'calendar' && (
        <main className="main-content">
          <section className="content-grid">
            <div className="calendar-panel" id="calendar" data-color-scheme="dark">
              <div className="calendar-layout">
                <nav
                  className={`category-filters ${filtersOpen ? 'is-open' : ''}`}
                  aria-label="Filter events by category and location"
                >
                  <div className="calendar-meta">
                    <span className="event-count" role="status">{filteredEvents.length} events</span>
                    {/* The number says how many filters are on, so a folded-away one isn't forgotten. */}
                    <button
                      type="button"
                      className={`filters-toggle ${filterCount > 0 ? 'active' : ''}`}
                      aria-expanded={filtersOpen}
                      onClick={() => setFiltersOpen((open) => !open)}
                    >
                      {filtersOpen ? 'Hide filters' : 'Show filters'}
                      {filterCount > 0 && ` (${filterCount})`}
                      <span aria-hidden="true">{filtersOpen ? ' ▴' : ' ▾'}</span>
                    </button>
                  </div>
                  {/* Buttons under their group headings (a heading picks its whole group); no groups = one list. */}
                  <div className="category-buttons">
                    {categoryButton(ALL)}
                    {categoryGroups.map((group) => {
                      if (!hasGroups) return group.categories.map((c) => categoryButton(c.name));
                      const names = group.categories.map((c) => c.name);
                      const whole = names.every((n) => activeCategories.includes(n));
                      const label = group.name || 'More';
                      return (
                        <div className="category-group" key={group.name || '\u0000more'}>
                          <button
                            type="button"
                            className={`category-group-heading ${whole ? 'active' : ''}`}
                            aria-pressed={whole}
                            title={whole ? `Unpick everything in ${label}` : `Pick everything in ${label}`}
                            onClick={() => toggleGroup(names)}
                          >
                            {label}
                          </button>
                          <div className="category-group-buttons">{names.map((name) => categoryButton(name))}</div>
                        </div>
                      );
                    })}
                  </div>

                  <LocationFilter groups={placeGroups} picked={activeLocations} onPick={setSelectedLocations} />
                </nav>

                <div
                  id="main-start"
                  tabIndex={-1}
                  className={`calendar-main ${isListView ? 'is-list' : ''}`}
                  onClick={isListView ? handleListClick : undefined}
                >
                  {loadError && <p className="empty-state" role="alert">{loadError}</p>}
                  {/* The astrological season sits right above the calendar (on phones: in its toolbar, under the month). */}
                  {!isPhone && (
                    <div className="calendar-season">
                      <CurrentSeason />
                    </div>
                  )}

                  <FullCalendar
                    ref={calendarRef}
                    plugins={[classicThemePlugin, dayGridPlugin, listPlugin, interactionPlugin]}
                    initialView={startView}
                    headerToolbar={{
                      left: 'prev,next today',
                      center: 'title',
                      right: `${LIST_VIEW},dayGridMonth${isPhone ? ' season' : ''}`,
                    }}
                    toolbarElements={{ season: () => <CurrentSeason /> }}
                    // The 7-day list is called "Week" on its button, which always opens this week, whatever month was open.
                    buttons={{
                      // What screen readers call the arrows and Today.
                      prev: { hint: isListView ? 'Previous week' : 'Previous month' },
                      next: { hint: isListView ? 'Next week' : 'Next month' },
                      today: { hint: isListView ? 'Today, this week' : 'Today, this month' },
                      [LIST_VIEW]: {
                        text: 'Week',
                        click: () => calendarRef.current?.getApi().changeView(LIST_VIEW, today),
                      },
                    }}
                    // Seattle's today, also for someone looking from another time zone.
                    now={today}
                    views={{
                      // Goes forward a week at a time, and not back before today (for admins too).
                      [LIST_VIEW]: { type: 'list', duration: { days: LIST_DAYS }, validRange: { start: today } },
                    }}
                    validRange={validRange}
                    events={shownEvents.map((e) => {
                      const colors = eventColors(e);
                      const category = categoryByName.get(normalizeCategory(e.category));
                      return {
                        id: e.key,
                        title: e.title,
                        start: e.start,
                        end: e.end ?? undefined,
                        color: colors.color,
                        contrastColor: readableTextColor(colors),
                        extendedProps: {
                          location: e.location,
                          source: e,
                          fillClass: category?.gradientColor ? `cat-fill-${category.id}` : '',
                        },
                      };
                    })}
                    eventDisplay="block"
                    // A night out ending before 6am the next day shows on its first day only;
                    // ending at 6am or later, it spans both days.
                    nextDayThreshold="06:00:00"
                    // List view: time, title, location and category tags, each in its own column (stacked on phones).
                    // Month: time and title, with the location on a line below.
                    eventContent={(arg) => (
                      <>
                        <span className="sr-only">{spokenEvent(arg.event.extendedProps.source as Shown)}</span>
                        {isListView ? (
                          <span className="list-event" aria-hidden="true">
                            <span className="list-event-time">
                              {(arg.event.extendedProps.source as CalendarEvent).timeUnknown
                                ? unknownTime(arg.event.extendedProps.source as CalendarEvent)
                                : arg.timeText}
                            </span>
                            <span className="list-event-title">{arg.event.title}</span>
                            <span className="list-event-location">{arg.event.extendedProps.location}</span>
                            <span className="list-event-categories">
                              {categoryTags(arg.event.extendedProps.source as CalendarEvent)}
                            </span>
                          </span>
                        ) : isPhone ? (
                          // Phones: just the title, small and wrapping, so it can be read in a narrow day.
                          <span className="block-event is-compact" aria-hidden="true">
                            <span className="block-event-title">{arg.event.title}</span>
                          </span>
                        ) : (
                          <span className="block-event" aria-hidden="true">
                            <span className="block-event-title">
                              {arg.timeText && !(arg.event.extendedProps.source as CalendarEvent).timeUnknown && (
                                <span className="block-event-time">{arg.timeText}</span>
                              )}
                              {arg.event.title}
                            </span>
                            {arg.event.extendedProps.location && (
                              <span className="block-event-location">{arg.event.extendedProps.location}</span>
                            )}
                          </span>
                        )}
                      </>
                    )}
                    blockEventClass={(info) => `cal-event ${info.event.extendedProps.fillClass ?? ''}`}
                    eventClick={handleEventClick}
                    eventMouseEnter={(info) => preloadOnHover((info.event.extendedProps.source as Shown).image)}
                    eventMouseLeave={() => window.clearTimeout(hoverTimer.current)}
                    dateClick={handleDateClick}
                    toolbarTitleClass="cal-title"
                    headerToolbarClass="cal-toolbar"
                    dayHeaderClass="cal-dayhead"
                    // Week list: each day's heading is a button (see handleListClick) with its number of events.
                    listDayHeaderClass="cal-list-head"
                    listDayBodyClass={(arg) => (openDays.includes(toDateString(arg.date)) ? '' : 'cal-list-folded')}
                    listDayHeaderContent={(arg) => {
                      const day = toDateString(arg.date);
                      const open = openDays.includes(day);
                      const count = dayCounts.get(day) ?? 0;
                      return arg.level === 0 ? (
                        <button type="button" className="cal-list-toggle" aria-expanded={open}>
                          <span className="cal-list-arrow" aria-hidden="true">
                            {open ? '▴' : '▾'}
                          </span>
                          {arg.text}
                          <span className="cal-list-count">
                            {count} {count === 1 ? 'event' : 'events'}
                          </span>
                        </button>
                      ) : (
                        arg.text
                      );
                    }}
                    dayCellClass="cal-day"
                    dayCellTopInnerClass="cal-day-top"
                    dayCellTopContent={(arg) => {
                      // FullCalendar's date markers hold the day in their UTC fields.
                      const day = arg.date.toISOString().slice(0, 10);
                      const moon = moons.get(day);
                      const season = seasons.get(day);
                      return (
                        <>
                          <span className="cal-day-marks">
                            {moon && <MoonIcon moon={moon} />}
                            {season && <SeasonIcon start={season} />}
                          </span>
                          <span className="cal-day-number">{arg.dayNumberText}</span>
                        </>
                      );
                    }}
                    // Phones: the list grows with its events, so only the page scrolls (no box scrolling inside it).
                    height={isListView && !isPhone ? '100%' : 'auto'}
                    datesSet={(info) => {
                      setViewType(info.view.type);
                      const from = toDateString(info.start);
                      const to = toDateString(info.end);
                      setRange((current) => (current.from === from && current.to === to ? current : { from, to }));
                    }}
                    dayMaxEvents={3}
                    weekends={true}
                    fixedWeekCount={false}
                  />
                </div>
              </div>
            </div>
          </section>
        </main>
      )}

      <footer className="footer">
        <span className="footer-brand">Leons Queer Calendar</span>
        {/* Pages made when the live site is built (see seo/): this is how search engines get to them. */}
        {HAS_EVENT_PAGES && (
          <nav className="footer-links" aria-label="More ways to browse">
            <a href="/events/">All events</a>
            <a href="/this-weekend/">This weekend</a>
          </nav>
        )}
        <span>Seattle, WA</span>
      </footer>

      {selectedEvent && !form && (
        <Dialog
          backdropClass="modal-backdrop"
          className={
            selectedEvent.image
              ? `event-modal has-image image-${imageShape?.image === selectedEvent.image ? imageShape.shape : 'square'}`
              : 'event-modal'
          }
          labelledBy="event-title"
          onClose={() => setSelectedEvent(null)}
        >
          <button
            className="modal-close"
            onClick={() => setSelectedEvent(null)}
            aria-label="Close event details"
          >
            ×
          </button>

          {selectedEvent.image && (
            <div className="modal-image-column">
              <button
                type="button"
                className="modal-image-button"
                onClick={() => setZoomedImage(selectedEvent.image)}
                aria-label="Show the image full screen"
              >
                <img
                  className="modal-image"
                  src={imageSrc(selectedEvent.image)}
                  alt={`Image for ${selectedEvent.title}`}
                  onLoad={(e) =>
                    setImageShape({ image: selectedEvent.image, shape: shapeOf(e.currentTarget) })
                  }
                />
              </button>
              <span className="modal-image-hint">Click image to enlarge</span>
            </div>
          )}

          <div className="modal-details">
            {admin.isAdmin && editingCategories === selectedEvent.key ? (
              <EventCategoriesEditor
                key={selectedEvent.key}
                categories={categories}
                current={categoriesOf(selectedEvent)}
                repeats={!!selectedEvent.series.recurrence}
                onSave={(names) => saveCategories(selectedEvent, names)}
                onCancel={() => setEditingCategories(null)}
              />
            ) : (
              (admin.isAdmin || categoriesOf(selectedEvent).length > 0) && (
                <div className="modal-categories">
                  {categoryTags(selectedEvent)}
                  {admin.isAdmin && (
                    <button type="button" className="edit-categories" onClick={() => setEditingCategories(selectedEvent.key)}>
                      {categoriesOf(selectedEvent).length > 0 ? 'Edit categories' : '+ Add categories'}
                    </button>
                  )}
                </div>
              )
            )}
            <h2 id="event-title">{selectedEvent.title}</h2>
            <p>{selectedEvent.description}</p>

            <div className="event-detail">
              <strong>Date & Time</strong>
              <span>
                {selectedEvent.timeUnknown ? (
                  <>
                    {formatDay(selectedEvent.start.slice(0, 10))} · {unknownTime(selectedEvent)}
                  </>
                ) : (
                  <>
                    {formatEventDate(selectedEvent.start)}
                    {selectedEvent.end && ` – ${formatEventDate(selectedEvent.end)}`}
                  </>
                )}
              </span>
            </div>

            {selectedEvent.series.recurrence && (
              <div className="event-detail">
                <strong>Repeats</strong>
                <span>{describeRecurrence(selectedEvent.series.recurrence, selectedEvent.series.start)}</span>
              </div>
            )}

            {selectedEvent.location && (
              <div className="event-detail">
                <strong>Location</strong>
                <span>
                  {(() => {
                    const url = locationOf(selectedEvent)?.url;
                    return url && isWebUrl(url) ? (
                      <a className="location-link-out" href={url} target="_blank" rel="noopener noreferrer">
                        {selectedEvent.location} ↗
                      </a>
                    ) : (
                      selectedEvent.location
                    );
                  })()}
                </span>
              </div>
            )}

            {selectedEvent.link && isWebUrl(selectedEvent.link) && (
              <div className="event-detail">
                <strong>Link</strong>
                <span>
                  <a className="location-link-out" href={selectedEvent.link} target="_blank" rel="noopener noreferrer">
                    More info ↗
                  </a>
                </span>
              </div>
            )}

            {admin.isAdmin && !selectedEvent.series.recurrence && (
              <div className="form-actions">
                <button className="danger-button" onClick={() => void handleDelete(selectedEvent)}>
                  Delete
                </button>
                <button
                  className="primary-button"
                  onClick={() => setForm({ event: selectedEvent.series })}
                >
                  Edit event
                </button>
              </div>
            )}

            {admin.isAdmin && selectedEvent.series.recurrence && (
              <div className="form-actions series-actions">
                <button className="danger-button" onClick={() => void handleDelete(selectedEvent)}>
                  Delete all dates
                </button>
                <button className="secondary-button" onClick={() => void handleSkip(selectedEvent)}>
                  Skip this date
                </button>
                <button className="secondary-button" onClick={() => setForm({ event: null, detach: selectedEvent })}>
                  Change this date only
                </button>
                <button className="primary-button" onClick={() => setForm({ event: selectedEvent.series })}>
                  Edit all dates
                </button>
              </div>
            )}
          </div>
        </Dialog>
      )}

      {zoomedImage && (
        <Dialog
          backdropClass="image-lightbox"
          label="Event image, full screen. Click or press Escape to close."
          onClose={() => setZoomedImage(null)}
          closeOnClick
        >
          <img src={imageSrc(zoomedImage)} alt="" />
        </Dialog>
      )}

      {managingCategories && admin.isAdmin && (
        <div className="modal-backdrop">
          <div className="event-modal wide">
            <CategoryManager
              categories={categories}
              events={events}
              getAccessToken={admin.getAccessToken}
              onChanged={reloadCategoriesAndEvents}
              onClose={() => setManagingCategories(false)}
            />
          </div>
        </div>
      )}

      {managingTaglines && admin.isAdmin && (
        <div className="modal-backdrop">
          <div className="event-modal wide">
            <TaglineManager
              taglines={taglines}
              getAccessToken={admin.getAccessToken}
              onChanged={async () => {
                const data = await taglinesApi.list();
                setTaglines(data);
                setTagline(pickTagline(data.map((t) => t.text), seattleToday()));
              }}
              onClose={() => setManagingTaglines(false)}
            />
          </div>
        </div>
      )}

      {managingLocations && admin.isAdmin && (
        <div className="modal-backdrop">
          <div className="event-modal wide">
            <LocationManager
              locations={locations}
              categories={categories}
              events={events}
              getAccessToken={admin.getAccessToken}
              onChanged={reloadLocationsAndEvents}
              onClose={() => setManagingLocations(false)}
            />
          </div>
        </div>
      )}

      {managingSources && admin.isAdmin && (
        <div className="modal-backdrop">
          <div className="event-modal wide">
            <SourceManager
              categories={categories}
              getAccessToken={admin.getAccessToken}
              onClose={() => setManagingSources(false)}
            />
          </div>
        </div>
      )}

      {reviewing && admin.isAdmin && !form && (
        <div className="modal-backdrop">
          <div className="event-modal wide">
            <ReviewQueue
              categories={categories}
              locations={locations}
              getAccessToken={admin.getAccessToken}
              onReview={(suggestion) => {
                setReviewing(false);
                setForm({ event: null, suggestion });
              }}
              onPendingChange={setPendingCount}
              onAdded={(added) => setEvents((current) => [...current, ...added])}
              onClose={() => setReviewing(false)}
            />
          </div>
        </div>
      )}

      {form && (
        <div className="modal-backdrop">
          <div className="event-modal wide">
            <EventForm
              key={form.suggestion?.id ?? form.detach?.key ?? form.event?.id ?? 'new'}
              event={form.event}
              draft={
                form.suggestion
                  ? draftFrom(form.suggestion)
                  : form.detach
                    ? { ...form.detach, recurrence: '', excludedDates: [] }
                    : undefined
              }
              heading={
                form.suggestion
                  ? 'Add found event'
                  : form.detach
                    ? `Change ${formatDay(form.detach.date)} only`
                    : undefined
              }
              allowRepeat={!form.detach}
              submitLabel={form.detach ? 'Save this date' : undefined}
              initialDate={form.initialDate}
              categories={categories}
              locations={locations}
              // Found events start with their location's categories (removable, like the rest).
              addLocationCategories={!!form.suggestion}
              getAccessToken={admin.getAccessToken}
              eventsOn={eventsOn}
              excludeId={form.event?.id ?? form.detach?.series.id}
              onSave={handleSave}
              onCancel={() => {
                if (form.suggestion) setReviewing(true);
                setForm(null);
              }}
              // A found event can be deleted right from its form: it leaves the review list (same as Dismiss).
              onDelete={form.suggestion ? () => deleteSuggestion(form.suggestion!) : undefined}
            />
          </div>
        </div>
      )}
    </div>
  );
}

export default App;
