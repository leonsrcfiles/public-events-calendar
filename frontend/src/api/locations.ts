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
  /** Instagram account the event bot reads (lowercase, no @), or ''. Optional: older snapshots don't have it. */
  instagram?: string;
  /** The neighborhood it's in (one of the admin's Neighborhoods list), or ''. Optional: older snapshots don't have it. */
  neighborhood?: string;
  /** Categories the event form adds by itself to events here. Optional: older snapshots don't have it. */
  categories?: string[];
  /** The admin's text about it, shown to visitors, or ''. Optional: older snapshots don't have it. */
  about?: string;
};

export type LocationInput = {
  name: string;
  address: string;
  url: string;
  eventsUrl: string;
  instagram: string;
  /** '' for none. */
  neighborhood: string;
  /** Names from the category list; [] for none. */
  categories: string[];
  /** '' for none. */
  about: string;
};

/** Longest text about a location (same as the API). */
export const ABOUT_MAX = 1000;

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

/** Alphabetical order for location names, ignoring a leading "The" ("The Cuff" sorts under C). Same rule as the API. */
export const compareLocations = (a: string, b: string) => {
  const key = (name: string) => normalizeLocation(name).replace(/^the /i, '');
  return key(a).localeCompare(key(b), undefined, { sensitivity: 'base' });
};

/** "@PonySeattle", "ponyseattle" or an instagram.com profile link → "ponyseattle"; '' when blank; null if not valid. */
export function normalizeInstagram(value: string): string | null {
  let s = value.trim();
  if (!s) return '';
  const link = s.match(/instagram\.com\/([^/?#\s]+)/i);
  if (link) s = link[1];
  s = s.replace(/^@/, '').toLowerCase();
  return /^[a-z0-9._]{1,30}$/.test(s) && !['p', 'reel', 'reels', 'explore', 'stories'].includes(s) ? s : null;
}

/** Only http(s) links are shown or saved. */
export const isWebUrl = (value: string) => /^https?:\/\/\S+$/i.test(value.trim());
