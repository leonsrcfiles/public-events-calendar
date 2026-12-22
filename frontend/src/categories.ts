// Categories now live in the database and are edited in the admin portal (Categories button).
// The starting list and colors are in backend/Events.Api/Data/CategorySetup.cs.

/** Same rule as the API: trimmed, single spaces, uppercase. */
export const normalizeCategory = (name: string) => name.trim().split(/\s+/).filter(Boolean).join(' ').toUpperCase();

/**
 * Every category of an event, color category first, normalized and without repeats.
 * (Events saved before an event could have several only have `category`.)
 */
export function categoriesOf(event: { category: string; categories?: string[] }) {
  const names = [event.category, ...(event.categories ?? [])].map(normalizeCategory).filter(Boolean);
  return [...new Set(names)];
}

/** The colors that paint a category: one color, or a gradient from `color` to `gradientColor`. */
export type CategoryColors = { color: string; gradientColor?: string | null };

/** CSS `background` value for a category: a solid color or a left-to-right gradient. */
export const categoryBackground = ({ color, gradientColor }: CategoryColors) =>
  gradientColor ? `linear-gradient(90deg, ${color}, ${gradientColor})` : color;

// WCAG relative luminance of a #rrggbb color.
function luminance(hex: string) {
  const channels = [1, 3, 5].map((i) => parseInt(hex.slice(i, i + 2), 16) / 255);
  if (channels.some(Number.isNaN)) return 1;
  const [r, g, b] = channels.map((c) => (c <= 0.03928 ? c / 12.92 : ((c + 0.055) / 1.055) ** 2.4));
  return 0.2126 * r + 0.7152 * g + 0.0722 * b;
}

const contrast = (a: number, b: number) => (Math.max(a, b) + 0.05) / (Math.min(a, b) + 0.05);

/**
 * Black or white, whichever stays easier to read across the whole background
 * (for a gradient, the text has to work on both ends).
 */
export function readableTextColor({ color, gradientColor }: CategoryColors) {
  const stops = [color, gradientColor].filter((c): c is string => !!c).map(luminance);
  const onBlack = Math.min(...stops.map((l) => contrast(l, 0)));
  const onWhite = Math.min(...stops.map((l) => contrast(l, 1)));
  return onBlack >= onWhite ? '#000000' : '#ffffff';
}

/** Same rule as the API for group names: trimmed, single spaces, capitalization kept ('' = no group). */
export const normalizeGroup = (name: string) => name.trim().split(/\s+/).filter(Boolean).join(' ');
export const sameGroup = (a: string, b: string) => normalizeGroup(a).toLowerCase() === normalizeGroup(b).toLowerCase();

export type CategoryGroup<T> = { name: string; categories: T[] };

/**
 * Categories (already in display order) sorted into their groups: groups in the order of their first category,
 * categories without a group last (name ''). With no groups at all, one unnamed group holds everything.
 */
export function groupCategories<T extends { group?: string }>(categories: T[]): CategoryGroup<T>[] {
  const groups: CategoryGroup<T>[] = [];
  const ungrouped: T[] = [];
  for (const c of categories) {
    const name = normalizeGroup(c.group ?? '');
    if (!name) {
      ungrouped.push(c);
      continue;
    }
    const group = groups.find((g) => sameGroup(g.name, name));
    if (group) group.categories.push(c);
    else groups.push({ name, categories: [c] });
  }
  if (ungrouped.length) groups.push({ name: '', categories: ungrouped });
  return groups;
}
