import type { Category } from '../api/categories';
import { categoryBackground, readableTextColor } from '../categories';

type Props = {
  /** The managed category list, in display order. */
  categories: Category[];
  /** The picked names. */
  picked: string[];
  onToggle: (name: string) => void;
  disabled?: boolean;
};

/** A chip per listed category, plus any unlisted one already picked. Picked ones are filled with their color. */
export function CategoryChips({ categories, picked, onToggle, disabled }: Props) {
  const names = [...categories.map((c) => c.name), ...picked.filter((n) => !categories.some((c) => c.name === n))];
  return (
    <div className="category-chips">
      {names.map((name) => {
        const listed = categories.find((c) => c.name === name);
        const on = picked.includes(name);
        return (
          <button
            key={name}
            type="button"
            className={`category-chip ${on ? 'on' : ''}`}
            aria-pressed={on}
            onClick={() => onToggle(name)}
            disabled={disabled}
            style={
              listed
                ? on
                  ? {
                      backgroundColor: listed.color,
                      backgroundImage: listed.gradientColor ? categoryBackground(listed) : 'none',
                      color: readableTextColor(listed),
                    }
                  : { borderColor: listed.color }
                : undefined
            }
          >
            {name}
            {!listed && ' (not in list)'}
          </button>
        );
      })}
    </div>
  );
}
