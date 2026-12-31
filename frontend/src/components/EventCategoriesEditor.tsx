import { useState } from 'react';
import type { Category } from '../api/categories';
import { CategoryChips } from './CategoryChips';

type Props = {
  /** The managed category list, in display order. */
  categories: Category[];
  /** The event's categories now, color category first. */
  current: string[];
  /** The event repeats, so the change applies to all its dates. */
  repeats: boolean;
  /** Saves the picked names (color category first); throws when it fails. */
  onSave: (names: string[]) => Promise<void>;
  onCancel: () => void;
};

/** Admin: change an event's categories right in its popup, without opening the whole form. */
export function EventCategoriesEditor({ categories, current, repeats, onSave, onCancel }: Props) {
  // Color category first: it paints the event on the calendar.
  const [picked, setPicked] = useState(current);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const toggle = (name: string) =>
    setPicked((names) => (names.includes(name) ? names.filter((n) => n !== name) : [...names, name]));

  async function save() {
    setSaving(true);
    setError(null);
    try {
      await onSave(picked);
    } catch (err) {
      setError(err instanceof Error ? err.message : "Couldn't save the categories.");
      setSaving(false);
    }
  }

  return (
    <div className="popup-categories" role="group" aria-label="Edit categories">
      <CategoryChips categories={categories} picked={picked} onToggle={toggle} disabled={saving} />
      {picked.length > 1 && (
        <label className="popup-categories-color">
          Color from
          <select
            value={picked[0]}
            onChange={(e) => setPicked([e.target.value, ...picked.filter((n) => n !== e.target.value)])}
            disabled={saving}
          >
            {[...picked].sort().map((name) => (
              <option key={name} value={name}>
                {name}
              </option>
            ))}
          </select>
        </label>
      )}
      {repeats && <span className="popup-categories-note">Changes every date of this repeating event.</span>}
      {error && <p className="form-error">{error}</p>}
      <div className="popup-categories-actions">
        <button type="button" className="row-button" onClick={() => void save()} disabled={saving || picked.join() === current.join()}>
          {saving ? 'Saving…' : 'Save categories'}
        </button>
        <button type="button" className="row-button quiet" onClick={onCancel} disabled={saving}>
          Cancel
        </button>
      </div>
    </div>
  );
}
