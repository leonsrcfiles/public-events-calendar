// Which tagline a visitor sees under the banner title: one picked at random from the admin's list, kept for the
// browser session (tab) and the day. A new session or a new day picks again (a different one when there's a choice).

/** Shown while the list loads, if it can't load, or if the admin has deleted every tagline. */
export const DEFAULT_TAGLINE = 'your presence is a gift. be generous.';

const KEY = 'lqc-tagline';
type Pick = { day: string; text: string };

function read(store: Storage | undefined): Pick | null {
  try {
    const value = JSON.parse(store?.getItem(KEY) ?? 'null') as Pick | null;
    return value && typeof value.text === 'string' && typeof value.day === 'string' ? value : null;
  } catch {
    return null; // storage blocked (private mode) or garbage
  }
}

function write(pick: Pick) {
  try {
    sessionStorage.setItem(KEY, JSON.stringify(pick));
    localStorage.setItem(KEY, JSON.stringify(pick)); // remembered across sessions, to avoid repeating the last one
  } catch {
    // storage blocked: a new pick on every page load, which is fine
  }
}

const safeSession = () => (typeof sessionStorage === 'undefined' ? undefined : sessionStorage);
const safeLocal = () => (typeof localStorage === 'undefined' ? undefined : localStorage);

/** This session's tagline for today, if one was picked already (shown right away, before the list loads). */
export function rememberedTagline(today: string): string | null {
  const pick = read(safeSession());
  return pick && pick.day === today ? pick.text : null;
}

/** This session's tagline for today: kept if it's still in the list, otherwise a new random pick. */
export function pickTagline(texts: string[], today: string): string {
  const choices = [...new Set(texts.map((t) => t.trim()).filter(Boolean))];
  if (choices.length === 0) return DEFAULT_TAGLINE;

  const current = read(safeSession());
  if (current && current.day === today && choices.includes(current.text)) return current.text;

  // A new session or day: anything but the last one seen, when there's a choice.
  const last = read(safeLocal())?.text;
  const pool = choices.length > 1 ? choices.filter((t) => t !== last) : choices;
  const text = pool[Math.floor(Math.random() * pool.length)];
  write({ day: today, text });
  return text;
}
