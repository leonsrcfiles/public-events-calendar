// Empty in development: Vite proxies /api to the backend.
const API_BASE = ((import.meta.env.VITE_API_BASE_URL as string | undefined) ?? '').replace(/\/$/, '');

/** Full URL for an API path (adds the API host in production). */
export const apiUrl = (path: string) => `${API_BASE}${path}`;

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
