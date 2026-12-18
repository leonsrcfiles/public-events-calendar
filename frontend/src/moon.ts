// New and full moons, computed in the browser (no API): Jean Meeus, "Astronomical Algorithms", ch. 49 (true
// phases, main periodic terms). Accurate to about a minute, far finer than the one-day icon needs. Computing a
// month's phases is a few dozen sines, so the calendar just works them out for the dates it shows.

export type MoonPhase = 'new' | 'full';
export type MoonEvent = { phase: MoonPhase; date: string; time: Date };

const RAD = Math.PI / 180;
const SYNODIC = 29.530588861;

// Julian Ephemeris Day of lunation k's new moon (k whole) or full moon (k + 0.5).
function phaseJde(k: number, phase: MoonPhase): number {
  const T = k / 1236.85;
  const T2 = T * T;
  const T3 = T2 * T;
  const T4 = T3 * T;
  const jde = 2451550.09766 + SYNODIC * k + 0.00015437 * T2 - 0.00000015 * T3 + 0.00000000073 * T4;
  const E = 1 - 0.002516 * T - 0.0000074 * T2;
  const M = (2.5534 + 29.1053567 * k - 0.0000014 * T2 - 0.00000011 * T3) * RAD;
  const Mp = (201.5643 + 385.81693528 * k + 0.0107582 * T2 + 0.00001238 * T3 - 0.000000058 * T4) * RAD;
  const F = (160.7108 + 390.67050284 * k - 0.0016118 * T2 - 0.00000227 * T3 + 0.000000011 * T4) * RAD;
  const Om = (124.7746 - 1.56375588 * k + 0.0020672 * T2 + 0.00000215 * T3) * RAD;
  const s = Math.sin;
  const [a, b, c, d, e] = phase === 'new' ? [-0.4072, 0.17241, 0.01608, 0.01039, 0.00739] : [-0.40614, 0.17302, 0.01614, 0.01043, 0.00734];
  const f = phase === 'new' ? -0.00514 : -0.00515;
  const g = phase === 'new' ? 0.00208 : 0.00209;
  const correction =
    a * s(Mp) +
    b * E * s(M) +
    c * s(2 * Mp) +
    d * s(2 * F) +
    e * E * s(Mp - M) +
    f * E * s(Mp + M) +
    g * E * E * s(2 * M) -
    0.00111 * s(Mp - 2 * F) -
    0.00057 * s(Mp + 2 * F) +
    0.00056 * E * s(2 * Mp + M) -
    0.00042 * s(3 * Mp) +
    0.00042 * E * s(M + 2 * F) +
    0.00038 * E * s(M - 2 * F) -
    0.00024 * E * s(2 * Mp - M) -
    0.00017 * s(Om) -
    0.00007 * s(Mp + 2 * M) +
    0.00004 * s(2 * Mp - 2 * F) +
    0.00004 * s(3 * M) +
    0.00003 * s(Mp + M - 2 * F) +
    0.00003 * s(2 * Mp + 2 * F) -
    0.00003 * s(Mp + M + 2 * F) +
    0.00003 * s(Mp - M + 2 * F) -
    0.00002 * s(Mp - M - 2 * F) -
    0.00002 * s(3 * Mp + M) +
    0.00002 * s(4 * Mp);
  return jde + correction;
}

// Julian day (TT, minus about 69 s for UTC) → Date.
const toDate = (jde: number) => new Date((jde - 2440587.5) * 86400000 - 69000);

const seattleDay = new Intl.DateTimeFormat('en-CA', {
  timeZone: 'America/Los_Angeles',
  year: 'numeric',
  month: '2-digit',
  day: '2-digit',
});

/** New and full moons whose Seattle date is from `from` to `to` (YYYY-MM-DD, inclusive), by date. */
export function moonPhases(from: string, to: string): Map<string, MoonEvent> {
  const result = new Map<string, MoonEvent>();
  const year = (d: string) => Number(d.slice(0, 4)) + (Number(d.slice(5, 7)) - 1) / 12;
  const first = Math.floor((year(from) - 2000) * 12.3685) - 1;
  const last = Math.ceil((year(to) - 2000) * 12.3685) + 1;
  for (let k = first; k <= last; k++) {
    for (const [phase, offset] of [['new', 0], ['full', 0.5]] as const) {
      const time = toDate(phaseJde(k + offset, phase));
      const date = seattleDay.format(time);
      if (date >= from && date <= to) result.set(date, { phase, date, time });
    }
  }
  return result;
}
