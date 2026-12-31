import { apiUrl, publicFileUrl, publicRead, request } from './http';

export type CalendarEvent = {
  id: string;
  title: string;
  description: string;
  location: string;
  /** The color category: it paints the event on the calendar ('' for none). */
  category: string;
  /** All the event's categories, color category first. (Missing from an older backend: use categoriesOf().) */
  categories?: string[];
  /** Uploaded image/GIF file name, or '' for none. Use imageSrc() to show it. */
  image: string;
  /** The event's own web page (tickets, Partiful…), or ''. Shown as "More info" in the event popup. */
  link: string;
  /** Local Seattle time without offset, e.g. 2026-12-09T10:00:00 */
  start: string;
  end: string | null;
  /** The start time isn't known: `start`'s time is a placeholder that isn't shown. (Missing from an older backend.) */
  timeUnknown?: boolean;
  color: string;
  /** How it repeats (see src/recurrence.ts), e.g. FREQ=WEEKLY;BYDAY=TH, or '' for a one-off. start/end are then the first date's. */
  recurrence: string;
  /** Dates a repeating event skips, YYYY-MM-DD. */
  excludedDates: string[];
};

export type EventInputData = Omit<CalendarEvent, 'id'>;

/** After changing one date of a repeating event: the series (null if that was its last date) and the new one-off. */
export type DetachResult = { series: CalendarEvent | null; event: CalendarEvent };

export const eventsApi = {
  list: () => publicRead<CalendarEvent[]>('events.json', '/api/events'),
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
  /** Repeating event: leave out one date (YYYY-MM-DD). Returns the updated series. */
  skipDate: (id: string, date: string, token: string) =>
    request<CalendarEvent>(
      `/api/events/${encodeURIComponent(id)}/skip`,
      { method: 'POST', body: JSON.stringify({ date }) },
      token,
    ),
  /** Repeating event: change one date on its own (it becomes a separate event). */
  detachDate: (id: string, date: string, data: EventInputData, token: string) =>
    request<DetachResult>(
      `/api/events/${encodeURIComponent(id)}/dates/${encodeURIComponent(date)}`,
      { method: 'POST', body: JSON.stringify(data) },
      token,
    ),
};

/** Largest image the API accepts (matches EventImages.MaxBytes). */
export const MAX_IMAGE_BYTES = 10 * 1024 * 1024;

export const imageSrc = (image: string) =>
  publicFileUrl(`images/${encodeURIComponent(image)}`) ?? apiUrl(`/api/images/${encodeURIComponent(image)}`);

// Flyers asked for already (kept, so the browser doesn't drop a download that's still going).
const preloaded = new Map<string, HTMLImageElement>();

/** Downloads a flyer before it's shown, so its event opens with the picture ready. Not when the visitor saves data. */
export function preloadImage(image: string) {
  const saveData = (navigator as { connection?: { saveData?: boolean } }).connection?.saveData;
  if (!image || saveData || preloaded.has(image)) return;
  const img = new Image();
  img.src = imageSrc(image);
  preloaded.set(image, img);
}

export const imagesApi = {
  /** Uploads an image or GIF and returns the name to store on the event. */
  upload: async (file: File, token: string) => {
    const body = new FormData();
    body.append('file', file);
    const result = await request<{ image: string }>('/api/images', { method: 'POST', body }, token);
    return result.image;
  },
};
