import { apiUrl, request } from './http';

export type CalendarEvent = {
  id: string;
  title: string;
  description: string;
  location: string;
  category: string;
  /** Uploaded image/GIF file name, or '' for none. Use imageSrc() to show it. */
  image: string;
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

/** Largest image the API accepts (matches EventImages.MaxBytes). */
export const MAX_IMAGE_BYTES = 10 * 1024 * 1024;

export const imageSrc = (image: string) => apiUrl(`/api/images/${encodeURIComponent(image)}`);

export const imagesApi = {
  /** Uploads an image or GIF and returns the name to store on the event. */
  upload: async (file: File, token: string) => {
    const body = new FormData();
    body.append('file', file);
    const result = await request<{ image: string }>('/api/images', { method: 'POST', body }, token);
    return result.image;
  },
};
