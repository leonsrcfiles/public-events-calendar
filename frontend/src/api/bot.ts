import { request } from './http';
import type { CalendarEvent, EventInputData } from './events';

/** An event the bot found, waiting for an admin to add or dismiss it. */
export type Suggestion = {
  id: string;
  locationId: number | null;
  location: string;
  title: string;
  description: string;
  category: string;
  /** Saved flyer, or ''. Use imageSrc(). */
  image: string;
  /** Seattle wall-clock time, e.g. 2026-12-12T21:00:00 */
  start: string;
  end: string | null;
  /** The events page it came from ('' for pasted posts). */
  sourceUrl: string;
  /** "high", "medium" or "low" */
  confidence: string;
  /** What to double-check, or ''. */
  notes: string;
  /** Repeat rule when it repeats (start is then the next date), or ''. */
  recurrence: string;
  /** The event's own page (to fill in the event's link), or '' when it only came from a shared events page. */
  eventLink: string;
};

export type BotRun = {
  id: number;
  trigger: 'daily' | 'manual' | string;
  scope: string;
  startedUtc: string;
  finishedUtc: string | null;
  postsRead: number;
  eventsFound: number;
  errors: number;
  log: string;
};

export type BotStatus = {
  running: boolean;
  claudeReady: boolean;
  dailyEnabled: boolean;
  dailyRunHour: number;
  pending: number;
  lastRun: BotRun | null;
};

/** What Claude made of a pasted post. */
export type PasteResult = {
  /** Events Claude found in it. */
  found: number;
  /** The ones added to the review list. */
  added: Suggestion[];
  /** Skipped: already on the calendar or waiting for review. */
  duplicates: number;
  /** Skipped: in the past or more than three months ahead (EventBot:MaxDaysAhead). */
  outOfRange: number;
};

export const suggestionsApi = {
  /** Reads pasted screenshots/text with Claude. Form fields: text, locationId (optional), files (up to 4 images). */
  read: (form: FormData, token: string) =>
    request<PasteResult>('/api/suggestions/read', { method: 'POST', body: form }, token),
  /** Pending suggestions, soonest first. */
  list: (token: string) => request<Suggestion[]>('/api/suggestions', {}, token),
  /** Adds the (edited) event to the calendar and returns it. */
  approve: (id: string, data: EventInputData, token: string) =>
    request<CalendarEvent>(
      `/api/suggestions/${encodeURIComponent(id)}/approve`,
      { method: 'POST', body: JSON.stringify(data) },
      token,
    ),
  dismiss: (id: string, token: string) =>
    request<void>(`/api/suggestions/${encodeURIComponent(id)}/dismiss`, { method: 'POST' }, token),
  /** "Dismiss all": dismisses these suggestions (the ones on screen) and returns how many were still waiting. */
  dismissMany: (ids: string[], token: string) =>
    request<{ dismissed: number }>('/api/suggestions/dismiss', { method: 'POST', body: JSON.stringify({ ids }) }, token),
};

export const botApi = {
  status: (token: string) => request<BotStatus>('/api/bot/status', {}, token),
  /** Starts a check of one location, or all when locationId is null. */
  /** includeDismissed: suggest again events dismissed before (and re-read pages read before). */
  run: (locationId: number | null, token: string, includeDismissed = false) =>
    request<BotRun>('/api/bot/run', { method: 'POST', body: JSON.stringify({ locationId, includeDismissed }) }, token),
};
