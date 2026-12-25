import { publicRead, request } from './http';

/** A line shown under the banner title; each visitor sees one picked at random (see src/taglines.ts). */
export type Tagline = { id: number; text: string };

const json = (method: string, body: unknown): RequestInit => ({ method, body: JSON.stringify(body) });

export const taglinesApi = {
  /** Every tagline (visitors read the published data/taglines.json, admins the API). */
  list: () => publicRead<Tagline[]>('taglines.json', '/api/taglines'),
  create: (text: string, token: string) => request<Tagline>('/api/taglines', json('POST', { text }), token),
  update: (id: number, text: string, token: string) => request<Tagline>(`/api/taglines/${id}`, json('PUT', { text }), token),
  remove: (id: number, token: string) => request<void>(`/api/taglines/${id}`, { method: 'DELETE' }, token),
};
