import { adminRead, request } from './http';

/** A neighborhood a location can be in (managed under Locations; not shown to visitors yet). */
export type Neighborhood = { id: number; name: string };

const json = (method: string, body: unknown): RequestInit => ({ method, body: JSON.stringify(body) });

export const neighborhoodsApi = {
  /** Every neighborhood, sorted by name (read live from the API: only the admin's Locations panel uses it). */
  list: () => adminRead<Neighborhood[]>('/api/neighborhoods'),
  create: (name: string, token: string) => request<Neighborhood>('/api/neighborhoods', json('POST', { name }), token),
  /** Rename: locations in it follow the new name. */
  update: (id: number, name: string, token: string) =>
    request<Neighborhood>(`/api/neighborhoods/${id}`, json('PUT', { name }), token),
  /** Delete: its locations are kept, without a neighborhood. */
  remove: (id: number, token: string) => request<void>(`/api/neighborhoods/${id}`, { method: 'DELETE' }, token),
};
