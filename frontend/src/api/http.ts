// Empty in development: Vite proxies /api to the backend.
const API_BASE = ((import.meta.env.VITE_API_BASE_URL as string | undefined) ?? '').replace(/\/$/, '');

/** Full URL for an API path (adds the API host in production). */
export const apiUrl = (path: string) => `${API_BASE}${path}`;

// In Azure, what the public calendar shows is published to Blob Storage (data/*.json, images/*), so visitors never
// wait for the API or the database to wake up. Empty in development: everything comes from the API.
const PUBLIC_DATA = ((import.meta.env.VITE_PUBLIC_DATA_URL as string | undefined) ?? '').replace(/\/$/, '');

/** Full URL of a published public file (e.g. images/<name>), or null when nothing is published (development). */
export const publicFileUrl = (path: string) => (PUBLIC_DATA ? `${PUBLIC_DATA}/${path}` : null);

// Signed-in admins read straight from the API, so they see their changes at once.
let liveReads = false;
export function setLiveReads(value: boolean) {
  liveReads = value;
}

/** Reads public data: the published snapshot file for visitors (falling back to the API), the API for admins. */
export async function publicRead<T>(file: string, apiPath: string): Promise<T> {
  if (PUBLIC_DATA && !liveReads) {
    try {
      const response = await fetch(`${PUBLIC_DATA}/data/${file}`, { cache: 'no-cache' });
      if (response.ok) return (await response.json()) as T;
    } catch {
      // Not published yet or unreachable: ask the API.
    }
  }
  return request<T>(apiPath);
}

export async function request<T>(path: string, init: RequestInit = {}, token?: string): Promise<T> {
  const headers = new Headers(init.headers);
  // JSON bodies are strings; FormData (file uploads) sets its own multipart Content-Type.
  if (typeof init.body === 'string') headers.set('Content-Type', 'application/json');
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
  if (response.status === 413) return 'That file is too big.';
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
