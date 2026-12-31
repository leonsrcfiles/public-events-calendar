import { useEffect, useState, type ChangeEvent, type ClipboardEvent, type FormEvent } from 'react';
import {
  imageSrc,
  imagesApi,
  MAX_IMAGE_BYTES,
  type CalendarEvent,
  type EventInputData,
} from '../api/events';
import type { Category } from '../api/categories';
import { isWebUrl, sameLocation, type Location } from '../api/locations';
import { categoriesOf, categoryBackground, readableTextColor } from '../categories';
import { shapeOf, type ImageShape } from '../imageShape';
import {
  describeRule,
  forStart,
  formatDay,
  formatRule,
  MAX_COUNT,
  MAX_INTERVAL,
  newRule,
  ordinal,
  parseRule,
  ruleDates,
  addDays,
  weekdayOf,
  WEEK_ORDER,
  WEEKDAY_NAMES,
  WEEKDAY_SHORT,
  type Frequency,
  type MonthlyDay,
  type RepeatRule,
} from '../recurrence';

/** An event already on the calendar, as listed beside the form for the start date. */
export type DayEvent = {
  key: string;
  /** The stored event's id (a repeating event's dates share it). */
  id: string;
  title: string;
  start: string;
  end?: string | null;
  /** `start`'s time is only a placeholder. */
  timeUnknown?: boolean;
  location: string;
  /** CSS background of its category fill (a color or a gradient). */
  fill: string;
};

type Props = {
  /** Existing event to edit, or null to create a new one. */
  event: CalendarEvent | null;
  /** Values to start a new event with (e.g. an event the bot found). */
  draft?: EventInputData;
  /** Heading instead of "Add event" / "Edit event". */
  heading?: string;
  /** Pre-filled start date (YYYY-MM-DD) when creating from a calendar click. */
  initialDate?: string;
  /** The managed category list, in display order. */
  categories: Category[];
  /** The managed location list, sorted by name. */
  locations: Location[];
  /** Start with the location's own categories added (events the bot found). Picking a location always adds them. */
  addLocationCategories?: boolean;
  /** Gets an admin access token (for image uploads). */
  getAccessToken: () => Promise<string>;
  /** Show the "Repeats" section (off when changing one date of a repeating event). Default true. */
  allowRepeat?: boolean;
  /** Save button text instead of "Save changes" / "Add event". */
  submitLabel?: string;
  /** Events already on the calendar on a date (YYYY-MM-DD), listed beside the form for its start date. */
  eventsOn?: (date: string) => DayEvent[];
  /** The stored event being edited (left out of that list). */
  excludeId?: string;
  onSave: (data: EventInputData) => Promise<void>;
  onCancel: () => void;
  /** Shows a Delete button (left of Cancel); it asks for confirmation itself. Used for events the bot found. */
  onDelete?: () => Promise<void>;
};

// "2026-12-19T21:30:00" → "9:30 PM"
function timeOf(value: string) {
  const h = Number(value.slice(11, 13));
  const m = value.slice(14, 16);
  return `${h % 12 || 12}${m === '00' ? '' : `:${m}`} ${h < 12 ? 'AM' : 'PM'}`;
}

// API times look like 2026-12-09T10:00:00; <input type="datetime-local"> wants 2026-12-09T10:00
const toInputValue = (value: string | null | undefined) => (value ? value.slice(0, 16) : '');
const toApiValue = (value: string) => (value ? `${value}:00` : null);

type MonthlyMode = 'day' | 'weeks';
type EndMode = 'never' | 'until' | 'count';

/** Weeks of the month to pick from: 1st–4th and the last. */
const MONTH_WEEKS = [1, 2, 3, 4, -1];

// Which week of its month a date is in: 1–4, or -1 (the last) for a 5th.
function weekOf(date: string) {
  const week = Math.floor((Number(date.slice(8, 10)) - 1) / 7) + 1;
  return week <= 4 ? week : -1;
}

// Every picked week on every picked day, e.g. weeks 1 and 3 on Monday → the 1st and 3rd Monday.
const combine = (weeks: number[], days: number[]): MonthlyDay[] =>
  weeks.flatMap((week) => days.map((day) => ({ week, day })));

// Points a monthly rule at the start date: the same day number, or the same week and weekday of the month.
function monthlyFor(rule: RepeatRule, mode: MonthlyMode, date: string): RepeatRule {
  if (mode === 'day') return { ...rule, monthDay: Number(date.slice(8, 10)), monthlyDays: [] };
  return { ...rule, monthDay: null, monthlyDays: [{ week: weekOf(date), day: weekdayOf(date) }] };
}

export function EventForm({
  event,
  draft,
  heading,
  initialDate,
  categories,
  locations,
  addLocationCategories = false,
  getAccessToken,
  allowRepeat = true,
  submitLabel,
  eventsOn,
  excludeId,
  onSave,
  onCancel,
  onDelete,
}: Props) {
  const base = event ?? draft;
  const [title, setTitle] = useState(base?.title ?? '');
  const [start, setStart] = useState(
    toInputValue(base?.start) || (initialDate ? `${initialDate}T18:00` : ''),
  );
  const [end, setEnd] = useState(toInputValue(base?.end));
  // The start time isn't known: the one in Starts is a placeholder visitors don't see.
  const [timeUnknown, setTimeUnknown] = useState(base?.timeUnknown ?? false);
  // The categories a location adds to its events (set under Locations), leaving out any no longer listed.
  const categoriesAt = (name: string) =>
    (locations.find((l) => sameLocation(l.name, name))?.categories ?? []).filter((n) =>
      categories.some((c) => c.name === n),
    );
  // The picked categories that came from the location. They can be taken off like any other, and picking another
  // location swaps them. An event that's already saved keeps what it has until its location is changed.
  const [fromLocation, setFromLocation] = useState<string[]>(() => {
    const own = base ? categoriesOf(base) : [];
    return addLocationCategories && base ? categoriesAt(base.location).filter((n) => !own.includes(n)) : [];
  });
  // All the event's categories, and which of them paints it on the calendar (the color category).
  const [picked, setPicked] = useState<string[]>(() => [...(base ? categoriesOf(base) : []), ...fromLocation]);
  const [category, setCategory] = useState(picked[0] ?? '');
  const [color, setColor] = useState(
    () => categories.find((c) => c.name === category && fromLocation.includes(c.name))?.color ?? base?.color ?? '#ffffff',
  );
  // Use the listed spelling when an older event's location matches a listed one.
  const [location, setLocation] = useState(() => {
    const current = base?.location?.trim() ?? '';
    return locations.find((l) => sameLocation(l.name, current))?.name ?? current;
  });
  const [description, setDescription] = useState(base?.description ?? '');
  const [image, setImage] = useState(base?.image ?? '');
  const [link, setLink] = useState(base?.link ?? '');
  // The image column is sized by the image's shape, like the event popup's; click the image to see it full screen.
  const [imageShape, setImageShape] = useState<{ image: string; shape: ImageShape } | null>(null);
  const [zoomed, setZoomed] = useState(false);
  // Repeating: the rule (null = doesn't repeat), how it ends, and the dates it skips.
  const [rule, setRule] = useState<RepeatRule | null>(() => {
    const parsed = parseRule(base?.recurrence);
    return parsed && base ? forStart(parsed, base.start.slice(0, 10)) : null;
  });
  const [endMode, setEndMode] = useState<EndMode>(rule?.until ? 'until' : rule?.count ? 'count' : 'never');
  const [until, setUntil] = useState(rule?.until ?? '');
  const [count, setCount] = useState(String(rule?.count ?? 10));
  const [skipped, setSkipped] = useState<string[]>(base?.excludedDates ?? []);
  const startDate = start.slice(0, 10);
  // The repeat options work before a start is picked: they use today until then (local date, YYYY-MM-DD).
  const ruleDate = startDate || new Date().toLocaleDateString('en-CA');
  const monthlyMode: MonthlyMode = rule?.monthDay != null ? 'day' : 'weeks';
  // The weeks and days picked for a monthly "certain weeks" repeat.
  const monthWeeks = [...new Set(rule?.monthlyDays.map((m) => m.week) ?? [])];
  const monthDays = [...new Set(rule?.monthlyDays.map((m) => m.day) ?? [])];
  const [uploading, setUploading] = useState(false);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);

  // Moving the start keeps a repeat that follows it (the start's weekday, or its day/weekday of the month).
  function handleStartChange(value: string) {
    // Before a start was picked, the repeat was based on today.
    const oldDate = ruleDate;
    const newDate = value.slice(0, 10);
    setStart(value);
    // Typing a time means it's known now (changing only the date doesn't).
    if (value.slice(11) !== start.slice(11)) setTimeUnknown(false);
    if (!rule || !oldDate || !newDate || oldDate === newDate) return;
    if (rule.freq === 'WEEKLY' && rule.weekdays.length === 1 && rule.weekdays[0] === weekdayOf(oldDate)) {
      setRule({ ...rule, weekdays: [weekdayOf(newDate)] });
    } else if (rule.freq === 'MONTHLY') {
      const only = rule.monthlyDays.length === 1 ? rule.monthlyDays[0] : null;
      if (monthlyMode === 'day') setRule(monthlyFor(rule, 'day', newDate));
      else if (only && only.week === weekOf(oldDate) && only.day === weekdayOf(oldDate)) {
        setRule(monthlyFor(rule, 'weeks', newDate));
      }
    }
  }

  function handleFrequencyChange(value: Frequency | '') {
    if (!value) {
      setRule(null);
      return;
    }
    const date = ruleDate;
    // Monthly starts on "certain weeks" (e.g. the 3rd Tuesday), the usual kind of monthly night.
    setRule(value === 'MONTHLY' ? monthlyFor(newRule(value, date), 'weeks', date) : newRule(value, date));
  }

  function toggleMonthWeek(week: number) {
    if (!rule) return;
    const weeks = monthWeeks.includes(week) ? monthWeeks.filter((w) => w !== week) : [...monthWeeks, week];
    const days = monthDays.length > 0 ? monthDays : [weekdayOf(ruleDate)];
    setRule({ ...rule, monthlyDays: combine(weeks, days) });
  }

  function toggleMonthDay(day: number) {
    if (!rule) return;
    const days = monthDays.includes(day) ? monthDays.filter((d) => d !== day) : [...monthDays, day];
    const weeks = monthWeeks.length > 0 ? monthWeeks : [weekOf(ruleDate)];
    setRule({ ...rule, monthlyDays: combine(weeks, days) });
  }

  function toggleWeekday(day: number) {
    if (!rule) return;
    const weekdays = rule.weekdays.includes(day) ? rule.weekdays.filter((d) => d !== day) : [...rule.weekdays, day];
    setRule({ ...rule, weekdays });
  }

  // The rule as it will be saved, with how it ends.
  function finalRule(): RepeatRule | null {
    if (!rule) return null;
    return {
      ...rule,
      until: endMode === 'until' && until ? until : null,
      count: endMode === 'count' ? Number(count) : null,
    };
  }

  const repeatPreview = (() => {
    const r = finalRule();
    if (!r || !startDate) return null;
    if (r.freq === 'WEEKLY' && r.weekdays.length === 0) return null;
    if (r.freq === 'MONTHLY' && r.monthDay === null && r.monthlyDays.length === 0) return null;
    const dates = ruleDates(r, startDate, startDate, addDays(startDate, 800), new Set(skipped)).slice(0, 4);
    return { text: describeRule(r, startDate), dates };
  })();

  // Picks the color category; the event's own color follows a listed category's color.
  function handleCategoryChange(value: string) {
    setCategory(value);
    const match = categories.find((c) => c.name === value);
    if (match) setColor(match.color);
  }

  // Picking a location adds its categories, and takes off the ones the previous location added.
  function handleLocationChange(value: string) {
    setLocation(value);
    const kept = picked.filter((n) => !fromLocation.includes(n));
    const added = categoriesAt(value).filter((n) => !kept.includes(n));
    const next = [...kept, ...added];
    setPicked(next);
    setFromLocation(added);
    if (!next.includes(category)) handleCategoryChange(next[0] ?? '');
  }

  // Turns a category on or off. The first one picked becomes the color category (before any the location added);
  // taking the color category off hands the color to the next picked one.
  function togglePicked(name: string) {
    if (picked.includes(name)) {
      const rest = picked.filter((n) => n !== name);
      setPicked(rest);
      setFromLocation(fromLocation.filter((n) => n !== name));
      if (category === name) handleCategoryChange(rest[0] ?? '');
    } else {
      setPicked([...picked, name]);
      if (!category || fromLocation.includes(category)) handleCategoryChange(name);
    }
  }

  // Chips: every listed category, plus any unlisted one this event already has.
  const chipNames = [...categories.map((c) => c.name), ...picked.filter((n) => !categories.some((c) => c.name === n))];

  async function handleImageChange(e: ChangeEvent<HTMLInputElement>) {
    const file = e.target.files?.[0];
    e.target.value = ''; // let the same file be picked again later
    if (file) await uploadImage(file);
  }

  // Ctrl+V / Cmd+V anywhere in the form: if the clipboard holds an image, upload it.
  // Pasting text into the other fields works as normal.
  function handlePaste(e: ClipboardEvent<HTMLFormElement>) {
    const file = Array.from(e.clipboardData.files).find((f) => f.type.startsWith('image/'));
    if (!file) return;
    e.preventDefault();
    if (!uploading && !saving) void uploadImage(file);
  }

  async function uploadImage(file: File) {
    setError(null);
    if (file.size > MAX_IMAGE_BYTES) {
      setError('Images can be up to 10 MB.');
      return;
    }

    setUploading(true);
    try {
      setImage(await imagesApi.upload(file, await getAccessToken()));
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Upload failed.');
    } finally {
      setUploading(false);
    }
  }

  // On the calendar, an event in a listed category is painted with the category's color or gradient.
  const listedCategory = categories.find((c) => c.name === category);

  useEffect(() => {
    if (!zoomed) return;
    const close = (e: KeyboardEvent) => {
      if (e.key === 'Escape') setZoomed(false);
    };
    window.addEventListener('keydown', close);
    return () => window.removeEventListener('keydown', close);
  }, [zoomed]);

  const shape = image && imageShape?.image === image ? imageShape.shape : 'square';

  // Delete (found events): the parent asks first, deletes and closes the form; errors stay on the form.
  async function runDelete() {
    if (!onDelete) return;
    setSaving(true);
    setError(null);
    try {
      await onDelete();
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Delete failed.');
    } finally {
      setSaving(false);
    }
  }

  async function handleSubmit(e: FormEvent) {
    e.preventDefault();
    setError(null);

    if (end && end < start) {
      setError('End time must be after the start time.');
      return;
    }

    if (link.trim() && !isWebUrl(link)) {
      setError('The link must start with http:// or https://.');
      return;
    }

    const repeat = allowRepeat ? finalRule() : null;
    if (repeat) {
      if (repeat.freq === 'WEEKLY' && repeat.weekdays.length === 0) {
        setError('Pick at least one day for the event to repeat on.');
        return;
      }
      if (repeat.freq === 'MONTHLY' && repeat.monthDay === null && repeat.monthlyDays.length === 0) {
        setError('Pick at least one week and one day of the month.');
        return;
      }
      if (!Number.isInteger(repeat.interval) || repeat.interval < 1 || repeat.interval > MAX_INTERVAL) {
        setError(`"Every" must be a number from 1 to ${MAX_INTERVAL}.`);
        return;
      }
      if (endMode === 'until' && (!until || until < startDate)) {
        setError('Pick an end date for the repeat, on or after the start.');
        return;
      }
      if (endMode === 'count' && (!Number.isInteger(repeat.count) || repeat.count! < 1 || repeat.count! > MAX_COUNT)) {
        setError(`The number of times must be from 1 to ${MAX_COUNT}.`);
        return;
      }
      if (repeatPreview && repeatPreview.dates.length === 0) {
        setError('This repeat has no dates left. Check the days and the end.');
        return;
      }
    }

    setSaving(true);
    try {
      await onSave({
        title: title.trim(),
        start: toApiValue(start)!,
        end: timeUnknown ? null : toApiValue(end),
        timeUnknown,
        category,
        // Color category first, then the others in the order they were picked.
        categories: [category, ...picked.filter((n) => n !== category)].filter(Boolean),
        image,
        link: link.trim(),
        color,
        location: location.trim(),
        description: description.trim(),
        recurrence: repeat ? formatRule(repeat) : '',
        excludedDates: repeat ? skipped.filter((d) => d > startDate) : [],
      });
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Something went wrong.');
      setSaving(false);
    }
  }

  // What's already on the calendar on the start date, so a clash or a duplicate shows while editing.
  const sameDay = eventsOn && startDate ? eventsOn(startDate).filter((e) => e.id !== excludeId) : [];

  return (
    <form
      className={`event-form ${image ? `has-image image-${shape}` : 'no-image'}${eventsOn ? ' with-day' : ''}`}
      onSubmit={handleSubmit}
      onPaste={handlePaste}
    >
      <h2>{heading ?? (event ? 'Edit event' : 'Add event')}</h2>

      {/* On a desktop the form is three columns (details + categories · repeats + description · image, as big as in
          the event popup), so it fits without scrolling; narrower screens get one column. */}
      <div className="event-form-columns">
        <div className="event-form-col">
          <label>
            Title
            <input value={title} onChange={(e) => setTitle(e.target.value)} required maxLength={200} />
          </label>

          <div className="form-row">
            <label>
              Starts
              <input
                type="datetime-local"
                value={start}
                onChange={(e) => handleStartChange(e.target.value)}
                required
              />
            </label>
            <label>
              Ends (optional)
              <input type="datetime-local" value={end} onChange={(e) => setEnd(e.target.value)} disabled={timeUnknown} />
            </label>
          </div>
          <label className="time-unknown">
            <input
              type="checkbox"
              checked={timeUnknown}
              onChange={(e) => {
                setTimeUnknown(e.target.checked);
                if (e.target.checked) setEnd('');
              }}
            />
            <span>Start time not known (visitors see “{image ? 'See flyer for time' : 'Time TBA'}”)</span>
          </label>

          <label>
            Location
            <select value={location} onChange={(e) => handleLocationChange(e.target.value)}>
              <option value="">No location</option>
              {locations.map((l) => (
                <option key={l.id} value={l.name}>
                  {l.name}
                </option>
              ))}
              {/* An older event can have a typed-in location that isn't listed: keep it selectable. */}
              {location && !locations.some((l) => l.name === location) && (
                <option value={location}>{location} (not in list)</option>
              )}
            </select>
            <span className="field-hint">Missing a place? Add it under Locations.</span>
          </label>

          <label>
            Link to the event (optional)
            <input
              type="url"
              value={link}
              onChange={(e) => setLink(e.target.value)}
              placeholder="https://…"
              maxLength={500}
            />
            <span className="field-hint">Tickets, Partiful or the venue's page for it. Shown as "More info" in the popup.</span>
          </label>

          <fieldset className="category-picker">
            <legend>Categories</legend>
            {fromLocation.length > 0 && (
              <span className="field-hint" role="status">
                Added for {location}: {fromLocation.join(', ')}. Click one below to take it off.
              </span>
            )}
            <div className="category-chips">
              {chipNames.map((name) => {
                const listed = categories.find((c) => c.name === name);
                const on = picked.includes(name);
                return (
                  <button
                    key={name}
                    type="button"
                    className={`category-chip ${on ? 'on' : ''}`}
                    aria-pressed={on}
                    onClick={() => togglePicked(name)}
                    style={
                      listed
                        ? on
                          ? {
                              backgroundColor: listed.color,
                              backgroundImage: listed.gradientColor ? categoryBackground(listed) : 'none',
                              color: readableTextColor(listed),
                            }
                          : { borderColor: listed.color }
                        : undefined
                    }
                  >
                    {name}
                    {!listed && ' (not in list)'}
                  </button>
                );
              })}
            </div>

            <div className="form-row">
              {picked.length > 1 && (
                <label>
                  Color from
                  <select
                    value={category}
                    onChange={(e) => {
                      handleCategoryChange(e.target.value);
                      // Chosen by hand now, so it stays the color when more are picked.
                      setFromLocation(fromLocation.filter((n) => n !== e.target.value));
                    }}
                  >
                    {picked.map((name) => (
                      <option key={name} value={name}>
                        {name}
                      </option>
                    ))}
                  </select>
                </label>
              )}
              {listedCategory ? (
                <div className="color-field">
                  <span className="field-label">Color</span>
                  <span
                    className="category-fill-preview"
                    style={{ background: categoryBackground(listedCategory) }}
                    title={`Uses the ${listedCategory.name} color. Change it under Categories.`}
                  />
                </div>
              ) : (
                <label className="color-field">
                  Color
                  <input type="color" value={color} onChange={(e) => setColor(e.target.value)} />
                </label>
              )}
            </div>
            <span className="field-hint">
              {picked.length > 1
                ? 'The event shows under every category picked, in the color of the one chosen above.'
                : 'Pick one or more. The first one picked colors the event.'}
            </span>
          </fieldset>
        </div>

        <div className="event-form-col">
          {allowRepeat && (
            <fieldset className="repeat-field">
              <legend className="field-label">Repeats</legend>
              <div className="repeat-row">
                <select
                  value={rule?.freq ?? ''}
                  onChange={(e) => handleFrequencyChange(e.target.value as Frequency | '')}
                  aria-label="How often it repeats"
                >
                  <option value="">Doesn't repeat</option>
                  <option value="WEEKLY">Weekly</option>
                  <option value="MONTHLY">Monthly</option>
                  <option value="DAILY">Daily</option>
                </select>
                {/* Weekly: every week or every other week (counted from the start date's week). */}
                {rule?.freq === 'WEEKLY' && rule.interval <= 2 && (
                  <select
                    value={rule.interval}
                    onChange={(e) => setRule({ ...rule, interval: Number(e.target.value) })}
                    aria-label="Every week or every other week"
                  >
                    <option value={1}>Every week</option>
                    <option value={2}>Every other week</option>
                  </select>
                )}
                {/* Other "every N" repeats only show for an event that already has one (older data). */}
                {rule && rule.interval > 1 && !(rule.freq === 'WEEKLY' && rule.interval <= 2) && (
                  <label className="repeat-inline">
                    every
                    <input
                      type="number"
                      min={1}
                      max={MAX_INTERVAL}
                      value={rule.interval}
                      onChange={(e) => setRule({ ...rule, interval: Math.max(1, Number(e.target.value) || 1) })}
                    />
                    {rule.freq === 'DAILY' ? 'day(s)' : rule.freq === 'WEEKLY' ? 'week(s)' : 'month(s)'}
                  </label>
                )}
              </div>

              {rule?.freq === 'WEEKLY' && (
                <div className="weekday-picker" role="group" aria-label="Days of the week">
                  {WEEK_ORDER.map((day) => (
                    <button
                      key={day}
                      type="button"
                      className={`weekday-button ${rule.weekdays.includes(day) ? 'active' : ''}`}
                      aria-pressed={rule.weekdays.includes(day)}
                      title={WEEKDAY_NAMES[day]}
                      onClick={() => toggleWeekday(day)}
                    >
                      {WEEKDAY_SHORT[day]}
                    </button>
                  ))}
                </div>
              )}

              {rule?.freq === 'MONTHLY' && (
                <>
                  <select
                    value={monthlyMode}
                    onChange={(e) => setRule(monthlyFor(rule, e.target.value as MonthlyMode, ruleDate))}
                    aria-label="Which day of the month"
                  >
                    <option value="weeks">On certain weeks, like the 1st and 3rd Monday</option>
                    <option value="day">On day {Number(ruleDate.slice(8, 10))} of the month</option>
                  </select>
                  {monthlyMode === 'weeks' && (
                    <>
                      <div className="weekday-picker" role="group" aria-label="Weeks of the month">
                        {MONTH_WEEKS.map((week) => (
                          <button
                            key={week}
                            type="button"
                            className={`weekday-button ${monthWeeks.includes(week) ? 'active' : ''}`}
                            aria-pressed={monthWeeks.includes(week)}
                            onClick={() => toggleMonthWeek(week)}
                          >
                            {week === -1 ? 'Last' : ordinal(week)}
                          </button>
                        ))}
                      </div>
                      <div className="weekday-picker" role="group" aria-label="Days of the week">
                        {WEEK_ORDER.map((day) => (
                          <button
                            key={day}
                            type="button"
                            className={`weekday-button ${monthDays.includes(day) ? 'active' : ''}`}
                            aria-pressed={monthDays.includes(day)}
                            title={WEEKDAY_NAMES[day]}
                            onClick={() => toggleMonthDay(day)}
                          >
                            {WEEKDAY_SHORT[day]}
                          </button>
                        ))}
                      </div>
                    </>
                  )}
                </>
              )}

              {rule && (
                <div className="repeat-row">
                  <select value={endMode} onChange={(e) => setEndMode(e.target.value as EndMode)} aria-label="When it ends">
                    <option value="never">No end date</option>
                    <option value="until">Ends on…</option>
                    <option value="count">Ends after…</option>
                  </select>
                  {endMode === 'until' && (
                    <input type="date" value={until} min={startDate} onChange={(e) => setUntil(e.target.value)} aria-label="Last date" />
                  )}
                  {endMode === 'count' && (
                    <label className="repeat-inline">
                      <input
                        type="number"
                        min={1}
                        max={MAX_COUNT}
                        value={count}
                        onChange={(e) => setCount(e.target.value)}
                      />
                      times
                    </label>
                  )}
                </div>
              )}

              {rule && repeatPreview && (
                <p className="field-hint">
                  {repeatPreview.text}.{' '}
                  {repeatPreview.dates.length > 0 && <>Next: {repeatPreview.dates.map((d) => formatDay(d)).join(' · ')}</>}
                  {repeatPreview.dates[0] && repeatPreview.dates[0] !== startDate && (
                    <> (it starts {formatDay(repeatPreview.dates[0])}, the first matching day)</>
                  )}
                </p>
              )}

              {rule && skipped.length > 0 && (
                <div className="skipped-dates">
                  <span className="field-hint">Skipped:</span>
                  {skipped.map((d) => (
                    <span key={d} className="skipped-date">
                      {formatDay(d, true)}
                      <button
                        type="button"
                        aria-label={`Bring back ${formatDay(d, true)}`}
                        title="Bring this date back"
                        onClick={() => setSkipped(skipped.filter((x) => x !== d))}
                      >
                        ×
                      </button>
                    </span>
                  ))}
                </div>
              )}
            </fieldset>
          )}

          <label>
            Description
            <textarea
              value={description}
              onChange={(e) => setDescription(e.target.value)}
              rows={4}
              maxLength={4000}
            />
          </label>
        </div>

        <div className="event-form-col event-form-image-col">
          <div className="image-field">
            <span className="field-label">Image or GIF (optional)</span>
            {image && (
              <>
                <button
                  type="button"
                  className="image-field-zoom"
                  onClick={() => setZoomed(true)}
                  aria-label="Show the image full screen"
                >
                  <img
                    className="image-field-preview"
                    src={imageSrc(image)}
                    alt=""
                    onLoad={(e) => setImageShape({ image, shape: shapeOf(e.currentTarget) })}
                  />
                </button>
              </>
            )}
            <div className="image-field-actions">
              <label className="secondary-button file-button">
                {uploading ? 'Uploading…' : image ? 'Replace image' : 'Upload image'}
                <input
                  type="file"
                  accept="image/jpeg,image/png,image/gif,image/webp"
                  onChange={(e) => void handleImageChange(e)}
                  disabled={uploading || saving}
                />
              </label>
              {image && (
                <button
                  type="button"
                  className="secondary-button"
                  onClick={() => setImage('')}
                  disabled={uploading || saving}
                >
                  Remove image
                </button>
              )}
            </div>
            <div
              className="paste-zone"
              tabIndex={0}
              role="button"
              aria-label="Paste an image: click here, then press Control V"
            >
              {uploading ? 'Uploading…' : 'Or click here and press Ctrl+V to paste a copied image'}
            </div>
            <span className="image-field-hint">
              {image && 'Click the image to enlarge it. '}JPEG, PNG, GIF or WebP, up to 10 MB.
            </span>
          </div>
        </div>

        {eventsOn && (
          <aside className="event-form-col event-form-day-col" aria-live="polite">
            <span className="field-label">
              {startDate ? `Already on ${formatDay(startDate)}` : 'Already on this day'}
            </span>
            {!startDate ? (
              <p className="day-empty">Pick a start date to see what’s on.</p>
            ) : sameDay.length === 0 ? (
              <p className="day-empty">Nothing else on the calendar.</p>
            ) : (
              <ul className="day-events">
                {sameDay.map((e) => {
                  const samePlace = !!location && !!e.location && sameLocation(e.location, location);
                  return (
                    <li key={e.key} className={samePlace ? 'same-place' : undefined}>
                      <span className="event-dot" style={{ background: e.fill }} aria-hidden="true" />
                      <span className="day-event-text">
                        <span className="day-event-time">
                          {e.timeUnknown ? 'Time not known' : timeOf(e.start)}
                          {e.end && e.end.slice(0, 10) === e.start.slice(0, 10) ? `–${timeOf(e.end)}` : ''}
                        </span>
                        <strong>{e.title}</strong>
                        {e.location && (
                          <span className="day-event-place">
                            {e.location}
                            {samePlace && <span className="same-place-tag">Same place</span>}
                          </span>
                        )}
                      </span>
                    </li>
                  );
                })}
              </ul>
            )}
          </aside>
        )}
      </div>

      {error && <p className="form-error">{error}</p>}

      <div className="form-actions">
        {onDelete && (
          <button type="button" className="danger-button" onClick={() => void runDelete()} disabled={saving}>
            Delete
          </button>
        )}
        <button type="button" className="secondary-button" onClick={onCancel} disabled={saving}>
          Cancel
        </button>
        <button type="submit" className="primary-button" disabled={saving || uploading}>
          {saving ? 'Saving…' : submitLabel ?? (event ? 'Save changes' : 'Add event')}
        </button>
      </div>

      {zoomed && image && (
        <div
          className="image-lightbox"
          onClick={() => setZoomed(false)}
          role="dialog"
          aria-label="Event image, full screen. Click or press Escape to close."
        >
          <img src={imageSrc(image)} alt="" />
        </div>
      )}
    </form>
  );
}
