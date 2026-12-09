import { useState, type FormEvent } from 'react';
import type { CalendarEvent, EventInputData } from '../api/events';
import type { Category } from '../api/categories';
import { categoryBackground, normalizeCategory } from '../categories';

type Props = {
  /** Existing event to edit, or null to create a new one. */
  event: CalendarEvent | null;
  /** Pre-filled start date (YYYY-MM-DD) when creating from a calendar click. */
  initialDate?: string;
  /** The managed category list, in display order. */
  categories: Category[];
  onSave: (data: EventInputData) => Promise<void>;
  onCancel: () => void;
};

// API times look like 2026-12-09T10:00:00; <input type="datetime-local"> wants 2026-12-09T10:00
const toInputValue = (value: string | null | undefined) => (value ? value.slice(0, 16) : '');
const toApiValue = (value: string) => (value ? `${value}:00` : null);

export function EventForm({ event, initialDate, categories, onSave, onCancel }: Props) {
  const [title, setTitle] = useState(event?.title ?? '');
  const [start, setStart] = useState(
    toInputValue(event?.start) || (initialDate ? `${initialDate}T18:00` : ''),
  );
  const [end, setEnd] = useState(toInputValue(event?.end));
  const [category, setCategory] = useState(normalizeCategory(event?.category ?? ''));
  const [color, setColor] = useState(event?.color ?? '#ffffff');
  const [location, setLocation] = useState(event?.location ?? '');
  const [description, setDescription] = useState(event?.description ?? '');
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);

  function handleCategoryChange(value: string) {
    setCategory(value);
    const match = categories.find((c) => c.name === value);
    if (match) setColor(match.color);
  }

  // On the calendar, an event in a listed category is painted with the category's color or gradient.
  const listedCategory = categories.find((c) => c.name === category);

  async function handleSubmit(e: FormEvent) {
    e.preventDefault();
    setError(null);

    if (end && end < start) {
      setError('End time must be after the start time.');
      return;
    }

    setSaving(true);
    try {
      await onSave({
        title: title.trim(),
        start: toApiValue(start)!,
        end: toApiValue(end),
        category,
        color,
        location: location.trim(),
        description: description.trim(),
      });
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Something went wrong.');
      setSaving(false);
    }
  }

  return (
    <form className="event-form" onSubmit={handleSubmit}>
      <h2>{event ? 'Edit event' : 'Add event'}</h2>

      <label>
        Title
        <input value={title} onChange={(e) => setTitle(e.target.value)} required maxLength={200} />
      </label>

      <div className="form-row">
        <label>
          Starts
          <input
            type="datetime-local"
            value={start}
            onChange={(e) => setStart(e.target.value)}
            required
          />
        </label>
        <label>
          Ends (optional)
          <input type="datetime-local" value={end} onChange={(e) => setEnd(e.target.value)} />
        </label>
      </div>

      <div className="form-row">
        <label>
          Category
          <select value={category} onChange={(e) => handleCategoryChange(e.target.value)}>
            <option value="">No category</option>
            {categories.map((c) => (
              <option key={c.id} value={c.name}>
                {c.name}
              </option>
            ))}
            {/* An older event can have a category that's no longer listed: keep it selectable. */}
            {category && !categories.some((c) => c.name === category) && (
              <option value={category}>{category} (not in list)</option>
            )}
          </select>
        </label>
        {listedCategory ? (
          <div className="color-field">
            <span className="field-label">Color</span>
            <span
              className="category-fill-preview"
              style={{ background: categoryBackground(listedCategory) }}
              title={`Uses the ${listedCategory.name} color. Change it under Categories.`}
            />
          </div>
        ) : (
          <label className="color-field">
            Color
            <input type="color" value={color} onChange={(e) => setColor(e.target.value)} />
          </label>
        )}
      </div>

      <label>
        Location
        <input value={location} onChange={(e) => setLocation(e.target.value)} maxLength={300} />
      </label>

      <label>
        Description
        <textarea
          value={description}
          onChange={(e) => setDescription(e.target.value)}
          rows={4}
          maxLength={4000}
        />
      </label>

      {error && <p className="form-error">{error}</p>}

      <div className="form-actions">
        <button type="button" className="secondary-button" onClick={onCancel} disabled={saving}>
          Cancel
        </button>
        <button type="submit" className="primary-button" disabled={saving}>
          {saving ? 'Saving…' : event ? 'Save changes' : 'Add event'}
        </button>
      </div>
    </form>
  );
}
