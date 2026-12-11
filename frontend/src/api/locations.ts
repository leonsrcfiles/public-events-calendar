import { publicRead, request } from './http';

export type Location = {
  id: number;
  /** As the admin wrote it, e.g. "KREMWERK". */
  name: string;
  /** Street address, or ''. */
  address: string;
  /** Where the location posts its events (Instagram, website...), or ''. Shown as a link. */
  url: string;
  /** A web page listing its upcoming events, read by the event bot, or ''. */
  eventsUrl: string;
};

export type LocationInput = { name: string; address: string; url: string; eventsUrl: string };

const json = (method: string, body: unknown): RequestInit => ({ method, body: JSON.stringify(body) });

export const locationsApi = {
  /** Every location, sorted by name. */
  list: () => publicRead<Location[]>('locations.json', '/api/locations'),
  create: (data: LocationInput, token: string) =>
    request<Location>('/api/locations', json('POST', data), token),
  update: (id: number, data: LocationInput, token: string) =>
    request<Location>(`/api/locations/${id}`, json('PUT', data), token),
  /** Move every event at `from` to location `into`; `from` is removed if it's a listed location. */
  merge: (from: string, into: number, token: string) =>
    request<Location>('/api/locations/merge', json('POST', { from, into }), token),
  remove: (id: number, token: string) =>
    request<void>(`/api/locations/${id}`, { method: 'DELETE' }, token),
};

/** Same rule as the API: trimmed, single spaces (capitalization is kept). */
export const normalizeLocation = (name: string) => name.trim().split(/\s+/).filter(Boolean).join(' ');

/** Same place, ignoring case and spacing. */
export const sameLocation = (a: string, b: string) =>
  normalizeLocation(a).toLowerCase() === normalizeLocation(b).toLowerCase();

/** Only http(s) links are shown or saved. */
export const isWebUrl = (value: string) => /^https?:\/\/\S+$/i.test(value.trim());
