import { request } from './http';

/** A page the event bot reads that lists events at many venues (managed under Sources; visitors never see these). */
export type Source = {
  id: number;
  name: string;
  /** The page the bot reads. */
  url: string;
  /** Categories the event form adds by itself to events found there. */
  categories: string[];
};

export type SourceInput = Omit<Source, 'id'>;

export const sourcesApi = {
  /** Every source, sorted by name (admins only). */
  list: (token: string) => request<Source[]>('/api/sources', {}, token),
  create: (data: SourceInput, token: string) =>
    request<Source>('/api/sources', { method: 'POST', body: JSON.stringify(data) }, token),
  update: (id: number, data: SourceInput, token: string) =>
    request<Source>(`/api/sources/${id}`, { method: 'PUT', body: JSON.stringify(data) }, token),
  /** Events already found there stay. */
  remove: (id: number, token: string) => request<void>(`/api/sources/${id}`, { method: 'DELETE' }, token),
};
