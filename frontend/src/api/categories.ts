import { publicRead, request } from './http';

export type Category = {
  id: number;
  /** Always uppercase, e.g. "ART". */
  name: string;
  color: string;
  /** Second color for a gradient (from `color` to this), or null for a single color. */
  gradientColor: string | null;
  /** Middle color of a three-color gradient (color → middleColor → gradientColor), or null. Missing from an older API. */
  middleColor?: string | null;
  sortOrder: number;
  /** Words the event bot looks for in found events, lowercase and comma-separated: "drag, drag king". */
  keywords: string;
  /** The group it's shown under in the filter bar, e.g. "Who it's for" ('' = none; missing from an older API). */
  group?: string;
};

export type CategoryInput = {
  name: string;
  color: string;
  gradientColor: string | null;
  /** '' for no middle color. */
  middleColor: string;
  keywords: string;
  group: string;
};

/** Same rule as the API: lowercase, trimmed, single spaces, no repeats, joined with ", ". */
export const normalizeKeywords = (keywords: string) =>
  [
    ...new Set(
      keywords
        .split(/[,;\n\r]/)
        .map((k) => k.trim().toLowerCase().split(/\s+/).filter(Boolean).join(' '))
        .filter(Boolean),
    ),
  ].join(', ');

const json = (method: string, body: unknown): RequestInit => ({ method, body: JSON.stringify(body) });

export const categoriesApi = {
  list: () => publicRead<Category[]>('categories.json', '/api/categories'),
  create: (data: CategoryInput, token: string) =>
    request<Category>('/api/categories', json('POST', data), token),
  update: (id: number, data: CategoryInput, token: string) =>
    request<Category>(`/api/categories/${id}`, json('PUT', data), token),
  /** Rename a group on all its categories (to '' takes them all out of the group). */
  renameGroup: (from: string, to: string, token: string) =>
    request<Category[]>('/api/categories/groups/rename', json('POST', { from, to }), token),
  reorder: (ids: number[], token: string) =>
    request<Category[]>('/api/categories/order', json('PUT', { ids }), token),
  /** Move every event tagged `from` into category `into`; `from` is removed if it's a listed category. */
  merge: (from: string, into: number, token: string) =>
    request<Category>('/api/categories/merge', json('POST', { from, into }), token),
  remove: (id: number, token: string) =>
    request<void>(`/api/categories/${id}`, { method: 'DELETE' }, token),
};
