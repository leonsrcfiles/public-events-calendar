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

// Empty in development: Vite proxies /api to the backend.
const API_BASE = ((import.meta.env.VITE_API_BASE_URL as string | undefined) ?? '').replace(/\/$/, '');

async function request<T>(path: string, init: RequestInit = {}, token?: string): Promise<T> {
  const headers = new Headers(init.headers);
  if (init.body) headers.set('Content-Type', 'application/json');
  if (token) headers.set('Authorization', `Bearer ${token}`);

  const response = await fetch(`${API_BASE}${path}`, { ...init, headers });
  if (!response.ok) {
    throw new Error(await describeError(response));
  }
  return response.status === 204 ? (undefined as T) : ((await response.json()) as T);
}

async function describeError(response: Response): Promise<string> {
  if (response.status === 401) return 'Your session has expired. Please sign in again.';
  if (response.status === 403) return "Your account isn't allowed to manage events.";
  if (response.status === 429) return 'Too many requests. Please wait a minute and try again.';
  try {
    const body = await response.json();
    if (body?.errors) {
      return Object.values(body.errors as Record<string, string[]>).flat().join(' ');
    }
    if (body?.title) return body.title as string;
  } catch {
    // not JSON
  }
  return `Request failed (${response.status}).`;
}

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
