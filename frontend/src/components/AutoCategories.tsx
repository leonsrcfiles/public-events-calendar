import type { Category } from '../api/categories';
import { categoryBackground, readableTextColor } from '../categories';

// Same limit as the API (EventCategories.MaxPerEvent).
const CATEGORIES_MAX = 12;

type Props = {
  /** The managed category list, in display order. */
  categories: Category[];
  /** The picked names. */
  names: string[];
  onPick: (names: string[]) => void;
  label: string;
};

/** The categories a location or source adds to its events: a tag for each (click to take it off) and a list to add more. */
export function AutoCategories({ categories, names, onPick, label }: Props) {
  return (
    <div className="location-categories" role="group" aria-label={label}>
      <span className="location-categories-label">Auto categories</span>
      {names.map((name) => {
        const fill = categories.find((c) => c.name === name);
        return (
          <button
            key={name}
            type="button"
            className="location-category"
            style={fill ? { background: categoryBackground(fill), color: readableTextColor(fill) } : undefined}
            onClick={() => onPick(names.filter((n) => n !== name))}
            title={`Stop adding ${name}`}
            aria-label={`Stop adding ${name}`}
          >
            {name} ×
          </button>
        );
      })}
      {names.length < CATEGORIES_MAX && (
        <select value="" onChange={(e) => e.target.value && onPick([...names, e.target.value])} aria-label={`${label}: add one`}>
          <option value="">+ Add</option>
          {categories
            .filter((c) => !names.includes(c.name))
            .map((c) => (
              <option key={c.id} value={c.name}>
                {c.name}
              </option>
            ))}
        </select>
      )}
    </div>
  );
}
