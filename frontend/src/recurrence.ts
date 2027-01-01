// Repeating events. The rule is a small subset of iCalendar's RRULE, stored on the event as text, for example
// FREQ=WEEKLY;BYDAY=TH (every Thursday), FREQ=MONTHLY;BYDAY=1SA (first Saturday of the month) or
// FREQ=MONTHLY;BYDAY=1MO,3MO (the 1st and 3rd Monday).
// The event's own start is the first date; its time and length apply to every date.
// The API has the same logic in backend/Events.Api/Services/Recurrence.cs: keep the two in step.
// All dates here are Seattle wall-clock dates written YYYY-MM-DD (no time zones involved).

export type Frequency = 'DAILY' | 'WEEKLY' | 'MONTHLY';

/** A weekday of the month: week 1–5 (1st–5th; months without a 5th are skipped) or -1 (the last); day 0 = Sunday … 6 = Saturday. */
export type MonthlyDay = { week: number; day: number };

export type RepeatRule = {
  freq: Frequency;
  /** Every 1, 2, 3… days/weeks/months. */
  interval: number;
  /** Weekly: days of the week, 0 = Sunday … 6 = Saturday. */
  weekdays: number[];
  /** Monthly by date: day of the month (1–31; months without it are skipped). */
  monthDay: number | null;
  /** Monthly by weekday, e.g. the 1st and 3rd Monday. */
  monthlyDays: MonthlyDay[];
  /** Last possible date (inclusive), YYYY-MM-DD. */
  until: string | null;
  /** Number of dates in all (skipped dates still count). */
  count: number | null;
};

export const MAX_INTERVAL = 99;
export const MAX_COUNT = 999;

const DAY_CODES = ['SU', 'MO', 'TU', 'WE', 'TH', 'FR', 'SA'];
export const WEEKDAY_NAMES = ['Sunday', 'Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday'];
export const WEEKDAY_SHORT = ['Sun', 'Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat'];
/** Monday first, for day pickers. */
export const WEEK_ORDER = [1, 2, 3, 4, 5, 6, 0];

// ---- Dates as day numbers ----

const DAY_MS = 86_400_000;

function parts(date: string) {
  const [y, m, d] = date.slice(0, 10).split('-').map(Number);
  return { y, m, d };
}

export const dayNumber = (date: string) => {
  const { y, m, d } = parts(date);
  return Math.round(Date.UTC(y, m - 1, d) / DAY_MS);
};

export const fromDayNumber = (n: number) => new Date(n * DAY_MS).toISOString().slice(0, 10);

export const addDays = (date: string, days: number) => fromDayNumber(dayNumber(date) + days);

/** 0 = Sunday … 6 = Saturday. */
export const weekdayOf = (date: string) => (((dayNumber(date) + 4) % 7) + 7) % 7;

const mondayFirst = (weekday: number) => (weekday + 6) % 7;

/** Sort order of a weekday of the month: by week (last after the 5th), then Monday first. */
const monthlyOrder = (m: MonthlyDay) => (m.week === -1 ? 6 : m.week) * 7 + mondayFirst(m.day);

const daysInMonth = (y: number, m: number) => new Date(Date.UTC(y, m, 0)).getUTCDate();

/** The same day a month earlier (the last day of a shorter month): how long events are kept, like AddMonths(-1) in the API. */
export function monthBefore(date: string): string {
  const { y, m, d } = parts(date);
  const day = Math.min(d, daysInMonth(y, m - 1));
  return fromDayNumber(Math.round(Date.UTC(y, m - 2, day) / DAY_MS));
}

/** Today's date in Seattle. */
export function seattleToday(): string {
  return new Intl.DateTimeFormat('en-CA', { timeZone: 'America/Los_Angeles' }).format(new Date());
}

// ---- Rules ----

export function newRule(freq: Frequency, start: string): RepeatRule {
  return forStart(
    { freq, interval: 1, weekdays: [], monthDay: null, monthlyDays: [], until: null, count: null },
    start,
  );
}

/** Reads a stored rule; null when empty or not understood. */
export function parseRule(text: string | null | undefined): RepeatRule | null {
  let value = (text ?? '').trim();
  if (value.toUpperCase().startsWith('RRULE:')) value = value.slice(6);
  if (!value) return null;

  const rule: RepeatRule = {
    freq: 'WEEKLY',
    interval: 1,
    weekdays: [],
    monthDay: null,
    monthlyDays: [],
    until: null,
    count: null,
  };
  let freq: Frequency | null = null;
  let byDay: string | null = null;

  for (const part of value.split(';').map((p) => p.trim()).filter(Boolean)) {
    const eq = part.indexOf('=');
    if (eq <= 0) return null;
    const key = part.slice(0, eq).trim().toUpperCase();
    const val = part.slice(eq + 1).trim().toUpperCase();
    switch (key) {
      case 'FREQ':
        if (val !== 'DAILY' && val !== 'WEEKLY' && val !== 'MONTHLY') return null;
        freq = val;
        break;
      case 'INTERVAL': {
        const n = Number(val);
        if (!Number.isInteger(n) || n < 1 || n > MAX_INTERVAL) return null;
        rule.interval = n;
        break;
      }
      case 'BYDAY':
        byDay = val;
        break;
      case 'BYMONTHDAY': {
        const n = Number(val);
        if (!Number.isInteger(n) || n < 1 || n > 31) return null;
        rule.monthDay = n;
        break;
      }
      case 'UNTIL':
        if (!/^\d{8}/.test(val)) return null;
        rule.until = `${val.slice(0, 4)}-${val.slice(4, 6)}-${val.slice(6, 8)}`;
        break;
      case 'COUNT': {
        const n = Number(val);
        if (!Number.isInteger(n) || n < 1 || n > MAX_COUNT) return null;
        rule.count = n;
        break;
      }
      case 'WKST':
        break;
      default:
        return null;
    }
  }
  if (!freq) return null;
  rule.freq = freq;

  if (byDay) {
    if (freq === 'WEEKLY') {
      for (const code of byDay.split(',').map((c) => c.trim()).filter(Boolean)) {
        const index = DAY_CODES.indexOf(code);
        if (index < 0) return null;
        if (!rule.weekdays.includes(index)) rule.weekdays.push(index);
      }
      rule.weekdays.sort((a, b) => mondayFirst(a) - mondayFirst(b));
    } else if (freq === 'MONTHLY') {
      for (const code of byDay.split(',').map((c) => c.trim()).filter(Boolean)) {
        const match = /^([+-]?\d)(SU|MO|TU|WE|TH|FR|SA)$/.exec(code);
        if (!match) return null;
        const week = Number(match[1]);
        if (![1, 2, 3, 4, 5, -1].includes(week)) return null;
        const day = DAY_CODES.indexOf(match[2]);
        if (!rule.monthlyDays.some((m) => m.week === week && m.day === day)) rule.monthlyDays.push({ week, day });
      }
      rule.monthlyDays.sort((a, b) => monthlyOrder(a) - monthlyOrder(b));
    } else {
      return null;
    }
  }
  if (freq !== 'MONTHLY') rule.monthDay = null;
  if (rule.monthDay !== null && rule.monthlyDays.length > 0) return null;
  if (rule.until !== null && rule.count !== null) return null;
  return rule;
}

/** Fills in what the rule leaves to the start date: the weekday (weekly) or the day of the month (monthly). */
export function forStart(rule: RepeatRule, start: string): RepeatRule {
  if (rule.freq === 'WEEKLY' && rule.weekdays.length === 0) return { ...rule, weekdays: [weekdayOf(start)] };
  if (rule.freq === 'MONTHLY' && rule.monthDay === null && rule.monthlyDays.length === 0) {
    return { ...rule, monthDay: parts(start).d };
  }
  return rule;
}

export function formatRule(rule: RepeatRule): string {
  const out = [`FREQ=${rule.freq}`];
  if (rule.interval !== 1) out.push(`INTERVAL=${rule.interval}`);
  if (rule.freq === 'WEEKLY' && rule.weekdays.length > 0) {
    const days = [...rule.weekdays].sort((a, b) => mondayFirst(a) - mondayFirst(b));
    out.push(`BYDAY=${days.map((d) => DAY_CODES[d]).join(',')}`);
  }
  if (rule.freq === 'MONTHLY' && rule.monthDay !== null) out.push(`BYMONTHDAY=${rule.monthDay}`);
  if (rule.freq === 'MONTHLY' && rule.monthlyDays.length > 0) {
    const days = [...rule.monthlyDays].sort((a, b) => monthlyOrder(a) - monthlyOrder(b));
    out.push(`BYDAY=${days.map((m) => `${m.week}${DAY_CODES[m.day]}`).join(',')}`);
  }
  if (rule.until) out.push(`UNTIL=${rule.until.replaceAll('-', '')}`);
  if (rule.count !== null) out.push(`COUNT=${rule.count}`);
  return out.join(';');
}

/** Whether a series starting on `start` falls on `date` (ignoring until/count). */
export function matches(rule: RepeatRule, start: string, date: string): boolean {
  const s = dayNumber(start);
  const d = dayNumber(date);
  if (d < s) return false;
  switch (rule.freq) {
    case 'DAILY':
      return (d - s) % rule.interval === 0;
    case 'WEEKLY': {
      const days = rule.weekdays.length > 0 ? rule.weekdays : [weekdayOf(start)];
      const wd = weekdayOf(date);
      if (!days.includes(wd)) return false;
      const weeks = (d - mondayFirst(wd) - (s - mondayFirst(weekdayOf(start)))) / 7;
      return weeks % rule.interval === 0;
    }
    case 'MONTHLY': {
      const a = parts(start);
      const b = parts(date);
      const months = (b.y - a.y) * 12 + b.m - a.m;
      if (months % rule.interval !== 0) return false;
      if (rule.monthlyDays.length > 0) {
        const wd = weekdayOf(date);
        const nth = Math.floor((b.d - 1) / 7) + 1;
        const last = b.d + 7 > daysInMonth(b.y, b.m);
        return rule.monthlyDays.some((m) => m.day === wd && (m.week === nth || (m.week === -1 && last)));
      }
      return b.d === (rule.monthDay ?? a.d);
    }
  }
}

/** The dates from `from` to `to` (inclusive) of a series starting on `start`, without skipped dates. */
export function ruleDates(
  rule: RepeatRule,
  start: string,
  from: string,
  to: string,
  skipped?: ReadonlySet<string>,
): string[] {
  const s = dayNumber(start);
  let last = dayNumber(rule.until && rule.until < to ? rule.until : to);
  if (last - s > 11_000) last = s + 11_000; // about 30 years
  const f = dayNumber(from);
  const result: string[] = [];
  let counted = 0;
  for (let n = s; n <= last; n++) {
    const date = fromDayNumber(n);
    if (!matches(rule, start, date)) continue;
    counted++;
    if (rule.count !== null && counted > rule.count) break;
    if (n >= f && !skipped?.has(date)) result.push(date);
  }
  return result;
}

// ---- Events ----

type Timed = { start: string; end: string | null; recurrence?: string; excludedDates?: string[] };

export type Occurrence = { date: string; start: string; end: string | null };

/** Each date of an event (just the event itself when it doesn't repeat) from `from` to `to`, inclusive. */
export function occurrencesOf(event: Timed, from: string, to: string): Occurrence[] {
  const first = event.start.slice(0, 10);
  const rule = parseRule(event.recurrence);
  if (!rule) {
    return first >= from && first <= to ? [{ date: first, start: event.start, end: event.end }] : [];
  }
  const startTime = event.start.slice(10);
  const endOffset = event.end ? dayNumber(event.end) - dayNumber(first) : 0;
  const endTime = event.end ? event.end.slice(10) : '';
  return ruleDates(forStart(rule, first), first, from, to, new Set(event.excludedDates ?? [])).map((date) => ({
    date,
    start: date + startTime,
    end: event.end ? addDays(date, endOffset) + endTime : null,
  }));
}

/** The first date of a series on or after `date`, or null when it's over. */
export function nextDate(event: Timed, date: string): string | null {
  return occurrencesOf(event, date, addDays(date, 800))[0]?.date ?? null;
}

// ---- Words ----

export const ordinal = (n: number) => (n === -1 ? 'last' : ['1st', '2nd', '3rd', '4th'][n - 1] ?? `${n}th`);

const joinWords = (words: string[]) =>
  words.length <= 1 ? (words[0] ?? '') : `${words.slice(0, -1).join(', ')} and ${words[words.length - 1]}`;

// "1st and 3rd Monday", "last Sunday", "1st and 3rd Monday and Wednesday", "1st Monday and 2nd Wednesday".
function describeMonthlyDays(days: MonthlyDay[]): string {
  const byDay = new Map<number, number[]>();
  for (const m of [...days].sort((a, b) => monthlyOrder(a) - monthlyOrder(b))) {
    byDay.set(m.day, [...(byDay.get(m.day) ?? []), m.week]);
  }
  const entries = [...byDay.entries()].sort((a, b) => mondayFirst(a[0]) - mondayFirst(b[0]));
  const sameWeeks = entries.every(([, weeks]) => weeks.join() === entries[0][1].join());
  if (sameWeeks) {
    return `${joinWords(entries[0][1].map(ordinal))} ${joinWords(entries.map(([day]) => WEEKDAY_NAMES[day]))}`;
  }
  return joinWords(entries.map(([day, weeks]) => `${joinWords(weeks.map(ordinal))} ${WEEKDAY_NAMES[day]}`));
}

const plural = (n: number, word: string) => (n === 1 ? word : `${n} ${word}s`);

export function formatDay(date: string, withYear = false): string {
  const { y, m, d } = parts(date);
  return new Date(Date.UTC(y, m - 1, d)).toLocaleDateString('en-US', {
    timeZone: 'UTC',
    weekday: 'short',
    month: 'short',
    day: 'numeric',
    ...(withYear ? { year: 'numeric' } : {}),
  });
}

/** "Every Thursday", "Every 2 weeks on Fri, Sat", "Monthly on the last Sunday", "… until Mar 1, 2027". */
export function describeRule(rule: RepeatRule, start: string): string {
  const r = forStart(rule, start);
  let text: string;
  switch (r.freq) {
    case 'DAILY':
      text = r.interval === 1 ? 'Every day' : `Every ${r.interval} days`;
      break;
    case 'WEEKLY': {
      const days =
        r.weekdays.length === 7
          ? 'every day'
          : r.weekdays.length === 1
            ? WEEKDAY_NAMES[r.weekdays[0]]
            : r.weekdays.map((d) => WEEKDAY_SHORT[d]).join(', ');
      text =
        r.interval === 1
          ? r.weekdays.length === 7
            ? 'Every day'
            : `Every ${days}`
          : r.interval === 2
            ? r.weekdays.length === 1
              ? `Every other ${days}`
              : `Every other week on ${days}`
            : `Every ${r.interval} weeks on ${days}`;
      break;
    }
    case 'MONTHLY': {
      const every = r.interval === 1 ? 'Monthly' : `Every ${plural(r.interval, 'month')}`;
      if (r.monthlyDays.length > 0) {
        const which = describeMonthlyDays(r.monthlyDays);
        text = r.interval === 1 ? `Every ${which}` : `${every} on the ${which}`;
      } else {
        text = `${every} on day ${r.monthDay}`;
      }
      break;
    }
  }
  if (r.until) {
    const { y, m, d } = parts(r.until);
    const until = new Date(Date.UTC(y, m - 1, d)).toLocaleDateString('en-US', {
      timeZone: 'UTC',
      month: 'short',
      day: 'numeric',
      year: 'numeric',
    });
    text += `, until ${until}`;
  }
  if (r.count !== null) text += `, ${r.count} ${r.count === 1 ? 'time' : 'times'}`;
  return text;
}

/** describeRule for a stored rule, or '' when the event doesn't repeat. */
export function describeRecurrence(recurrence: string | null | undefined, start: string): string {
  const rule = parseRule(recurrence);
  return rule ? describeRule(rule, start.slice(0, 10)) : '';
}
