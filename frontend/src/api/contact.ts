export type ContactMessage = {
  name: string;
  email: string;
  subject: string;
  message: string;
  /** Honeypot: always empty for real people. */
  website: string;
};

const API_BASE = ((import.meta.env.VITE_API_BASE_URL as string | undefined) ?? '').replace(/\/$/, '');

export async function sendContactMessage(data: ContactMessage): Promise<void> {
  let response: Response;
  try {
    response = await fetch(`${API_BASE}/api/contact`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(data),
    });
  } catch {
    throw new Error("Couldn't reach the server. Check your connection and try again.");
  }

  if (response.ok) return;

  if (response.status === 429) {
    throw new Error("You've sent a few messages already. Please try again in an hour.");
  }
  try {
    const body = await response.json();
    if (body?.errors) {
      throw new Error(Object.values(body.errors as Record<string, string[]>).flat().join(' '));
    }
    if (body?.detail) throw new Error(body.detail as string);
  } catch (err) {
    if (err instanceof Error && !(err instanceof SyntaxError)) throw err;
  }
  throw new Error(`Something went wrong (${response.status}). Please try again later.`);
}
