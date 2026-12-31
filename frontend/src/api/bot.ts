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
  /** The events page it came from ('' for posts pasted before Dec 2026). */
  sourceUrl: string;
  /** "high", "medium" or "low" */
  confidence: string;
  /** What to double-check, or ''. */
  notes: string;
  /** Repeat rule when it repeats (start is then the next date), or ''. */
  recurrence: string;
  /** The event's own page (to fill in the event's link), or '' when it only came from a shared events page. */
  eventLink: string;
  /** The source it came from (a page listing many venues, see Sources), or ''. Missing from an older backend. */
  source?: string;
  /** That source's own categories, for the event form to add. */
  sourceCategories?: string[];
  /** The page stated no time: `start`'s is a placeholder. */
  timeUnknown?: boolean;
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
  /** Instagram is connected (EventBot:Instagram:AccessToken is set). */
  instagramReady: boolean;
  dailyEnabled: boolean;
  dailyRunHour: number;
  pending: number;
  lastRun: BotRun | null;
};

export const suggestionsApi = {
  /** Pending suggestions, soonest first. */
  list: (token: string) => request<Suggestion[]>('/api/suggestions', {}, token),
  /** Adds the (edited) event to the calendar and returns it. */
  approve: (id: string, data: EventInputData, token: string) =>
    request<CalendarEvent>(
      `/api/suggestions/${encodeURIComponent(id)}/approve`,
      { method: 'POST', body: JSON.stringify(data) },
      token,
    ),
  /** "Add all": adds these suggestions to the calendar as they are, and returns the new events. */
  approveMany: (ids: string[], token: string) =>
    request<{ events: CalendarEvent[] }>('/api/suggestions/approve', { method: 'POST', body: JSON.stringify({ ids }) }, token),
  dismiss: (id: string, token: string) =>
    request<void>(`/api/suggestions/${encodeURIComponent(id)}/dismiss`, { method: 'POST' }, token),
  /** "Dismiss all": dismisses these suggestions (the ones on screen) and returns how many were still waiting. */
  dismissMany: (ids: string[], token: string) =>
    request<{ dismissed: number }>('/api/suggestions/dismiss', { method: 'POST', body: JSON.stringify({ ids }) }, token),
};

export const botApi = {
  status: (token: string) => request<BotStatus>('/api/bot/status', {}, token),
  /** Starts a check of one location or one source, or of everything when both are null. */
  /** includeDismissed: suggest again events dismissed before (and re-read pages read before). */
  run: (target: { locationId?: number; sourceId?: number }, token: string, includeDismissed = false) =>
    request<BotRun>(
      '/api/bot/run',
      {
        method: 'POST',
        body: JSON.stringify({ locationId: target.locationId ?? null, sourceId: target.sourceId ?? null, includeDismissed }),
      },
      token,
    ),
};
