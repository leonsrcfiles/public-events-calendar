import { request } from './http';

export type Category = {
  id: number;
  /** Always uppercase, e.g. "ART". */
  name: string;
  color: string;
  /** Second color for a gradient (from `color` to this), or null for a single color. */
  gradientColor: string | null;
  sortOrder: number;
};

export type CategoryInput = { name: string; color: string; gradientColor: string | null };

const json = (method: string, body: unknown): RequestInit => ({ method, body: JSON.stringify(body) });

export const categoriesApi = {
  list: () => request<Category[]>('/api/categories'),
  create: (data: CategoryInput, token: string) =>
    request<Category>('/api/categories', json('POST', data), token),
  update: (id: number, data: CategoryInput, token: string) =>
    request<Category>(`/api/categories/${id}`, json('PUT', data), token),
  reorder: (ids: number[], token: string) =>
    request<Category[]>('/api/categories/order', json('PUT', { ids }), token),
  /** Move every event tagged `from` into category `into`; `from` is removed if it's a listed category. */
  merge: (from: string, into: number, token: string) =>
    request<Category>('/api/categories/merge', json('POST', { from, into }), token),
  remove: (id: number, token: string) =>
    request<void>(`/api/categories/${id}`, { method: 'DELETE' }, token),
};
