// Astrological (tropical zodiac) seasons, computed in the browser like the moon phases (no API, no yearly list).
// A season starts when the Sun's apparent longitude crosses a multiple of 30° (0° = Aries, at the March equinox).
// Sun position: Jean Meeus, "Astronomical Algorithms", ch. 25 (low accuracy, about 0.01°, so within ~15 minutes).

export type ZodiacSign = {
  name: string;
  /** The sign's symbol, with U+FE0E so phones draw it as text, not as a colored emoji. */
  glyph: string;
};

/** A season start: the sign that begins, its Seattle date (YYYY-MM-DD) and the moment. */
export type SeasonStart = { sign: ZodiacSign; date: string; time: Date };

const NAMES = ['Aries', 'Taurus', 'Gemini', 'Cancer', 'Leo', 'Virgo', 'Libra', 'Scorpio', 'Sagittarius', 'Capricorn', 'Aquarius', 'Pisces'];
export const SIGNS: ZodiacSign[] = NAMES.map((name, i) => ({ name, glyph: String.fromCodePoint(0x2648 + i) + '\uFE0E' }));

const RAD = Math.PI / 180;
const DAY_MS = 86400000;
const norm = (deg: number) => ((deg % 360) + 360) % 360;

// Date ↔ Julian Ephemeris Day (TT is about 69 s ahead of UTC).
const toJde = (time: Date) => (time.getTime() + 69000) / DAY_MS + 2440587.5;
const toDate = (jde: number) => new Date((jde - 2440587.5) * DAY_MS - 69000);

/** The Sun's apparent ecliptic longitude in degrees (0–360). */
function sunLongitude(jde: number): number {
  const T = (jde - 2451545) / 36525;
  const L0 = 280.46646 + 36000.76983 * T + 0.0003032 * T * T;
  const M = (357.52911 + 35999.05029 * T - 0.0001537 * T * T) * RAD;
  const C =
    (1.914602 - 0.004817 * T - 0.000014 * T * T) * Math.sin(M) +
    (0.019993 - 0.000101 * T) * Math.sin(2 * M) +
    0.000289 * Math.sin(3 * M);
  const omega = (125.04 - 1934.136 * T) * RAD;
  return norm(L0 + C - 0.00569 - 0.00478 * Math.sin(omega));
}

/** The sign the Sun is in at `time` (default: now). */
export function signAt(time: Date = new Date()): ZodiacSign {
  return SIGNS[Math.floor(sunLongitude(toJde(time)) / 30) % 12];
}

// When the Sun reaches `target` degrees, starting from a guess within a couple of weeks (Meeus eq. 27.1's method).
function crossing(target: number, guess: number): number {
  let jde = guess;
  for (let i = 0; i < 8; i++) {
    const diff = ((target - sunLongitude(jde) + 540) % 360) - 180; // -180…180
    jde += 58 * Math.sin(diff * RAD);
    if (Math.abs(diff) < 1e-6) break;
  }
  return jde;
}

const seattleDay = new Intl.DateTimeFormat('en-CA', {
  timeZone: 'America/Los_Angeles',
  year: 'numeric',
  month: '2-digit',
  day: '2-digit',
});

/** Season starts whose Seattle date is from `from` to `to` (YYYY-MM-DD, inclusive), by date. */
export function seasonStarts(from: string, to: string): Map<string, SeasonStart> {
  const result = new Map<string, SeasonStart>();
  const start = toJde(new Date(`${from}T00:00:00Z`)) - 2;
  const end = toJde(new Date(`${to}T00:00:00Z`)) + 3;
  // Walk 30° at a time from the boundary just before the range; the Sun moves about 1° a day.
  let k = Math.floor(sunLongitude(start) / 30);
  let guess = start - (sunLongitude(start) - k * 30);
  for (let n = 0; n < 40; n++, k++) {
    const jde = crossing(norm(k * 30), guess);
    if (jde > end) break;
    const time = toDate(jde);
    const date = seattleDay.format(time);
    if (date >= from && date <= to) result.set(date, { sign: SIGNS[((k % 12) + 12) % 12], date, time });
    guess = jde + 30.4;
  }
  return result;
}
