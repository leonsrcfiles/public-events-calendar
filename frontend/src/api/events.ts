import { request } from './http';

export type CalendarEvent = {
  id: string;
  title: string;
  description: string;
  location: string;
  category: string;
  /** Local Seattle time without offset, e.g. 2026-12-09T10:00:00 */
  start: string;
  end: string | null;
  color: string;
};

export type EventInputData = Omit<CalendarEvent, 'id'>;

export const eventsApi = {
  list: () => request<CalendarEvent[]>('/api/events'),
  create: (data: EventInputData, token: string) =>
    request<CalendarEvent>('/api/events', { method: 'POST', body: JSON.stringify(data) }, token),
  update: (id: string, data: EventInputData, token: string) =>
    request<CalendarEvent>(
      `/api/events/${encodeURIComponent(id)}`,
      { method: 'PUT', body: JSON.stringify(data) },
      token,
    ),
  remove: (id: string, token: string) =>
    request<void>(`/api/events/${encodeURIComponent(id)}`, { method: 'DELETE' }, token),
};
