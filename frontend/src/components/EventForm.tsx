import { useState, type ChangeEvent, type ClipboardEvent, type FormEvent } from 'react';
import {
  imageSrc,
  imagesApi,
  MAX_IMAGE_BYTES,
  type CalendarEvent,
  type EventInputData,
} from '../api/events';
import type { Category } from '../api/categories';
import { sameLocation, type Location } from '../api/locations';
import { categoryBackground, normalizeCategory } from '../categories';

type Props = {
  /** Existing event to edit, or null to create a new one. */
  event: CalendarEvent | null;
  /** Values to start a new event with (e.g. an event the bot found). */
  draft?: EventInputData;
  /** Heading instead of "Add event" / "Edit event". */
  heading?: string;
  /** Pre-filled start date (YYYY-MM-DD) when creating from a calendar click. */
  initialDate?: string;
  /** The managed category list, in display order. */
  categories: Category[];
  /** The managed location list, sorted by name. */
  locations: Location[];
  /** Gets an admin access token (for image uploads). */
  getAccessToken: () => Promise<string>;
  onSave: (data: EventInputData) => Promise<void>;
  onCancel: () => void;
};

// API times look like 2026-12-09T10:00:00; <input type="datetime-local"> wants 2026-12-09T10:00
const toInputValue = (value: string | null | undefined) => (value ? value.slice(0, 16) : '');
const toApiValue = (value: string) => (value ? `${value}:00` : null);

export function EventForm({ event, draft, heading, initialDate, categories, locations, getAccessToken, onSave, onCancel }: Props) {
  const base = event ?? draft;
  const [title, setTitle] = useState(base?.title ?? '');
  const [start, setStart] = useState(
    toInputValue(base?.start) || (initialDate ? `${initialDate}T18:00` : ''),
  );
  const [end, setEnd] = useState(toInputValue(base?.end));
  const [category, setCategory] = useState(normalizeCategory(base?.category ?? ''));
  const [color, setColor] = useState(base?.color ?? '#ffffff');
  // Use the listed spelling when an older event's location matches a listed one.
  const [location, setLocation] = useState(() => {
    const current = base?.location?.trim() ?? '';
    return locations.find((l) => sameLocation(l.name, current))?.name ?? current;
  });
  const [description, setDescription] = useState(base?.description ?? '');
  const [image, setImage] = useState(base?.image ?? '');
  const [uploading, setUploading] = useState(false);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);

  function handleCategoryChange(value: string) {
    setCategory(value);
    const match = categories.find((c) => c.name === value);
    if (match) setColor(match.color);
  }

  async function handleImageChange(e: ChangeEvent<HTMLInputElement>) {
    const file = e.target.files?.[0];
    e.target.value = ''; // let the same file be picked again later
    if (file) await uploadImage(file);
  }

  // Ctrl+V / Cmd+V anywhere in the form: if the clipboard holds an image, upload it.
  // Pasting text into the other fields works as normal.
  function handlePaste(e: ClipboardEvent<HTMLFormElement>) {
    const file = Array.from(e.clipboardData.files).find((f) => f.type.startsWith('image/'));
    if (!file) return;
    e.preventDefault();
    if (!uploading && !saving) void uploadImage(file);
  }

  async function uploadImage(file: File) {
    setError(null);
    if (file.size > MAX_IMAGE_BYTES) {
      setError('Images can be up to 10 MB.');
      return;
    }

    setUploading(true);
    try {
      setImage(await imagesApi.upload(file, await getAccessToken()));
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Upload failed.');
    } finally {
      setUploading(false);
    }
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
        image,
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
    <form className="event-form" onSubmit={handleSubmit} onPaste={handlePaste}>
      <h2>{heading ?? (event ? 'Edit event' : 'Add event')}</h2>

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
        <select value={location} onChange={(e) => setLocation(e.target.value)}>
          <option value="">No location</option>
          {locations.map((l) => (
            <option key={l.id} value={l.name}>
              {l.name}
            </option>
          ))}
          {/* An older event can have a typed-in location that isn't listed: keep it selectable. */}
          {location && !locations.some((l) => l.name === location) && (
            <option value={location}>{location} (not in list)</option>
          )}
        </select>
        <span className="field-hint">Missing a place? Add it under Locations.</span>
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

      <div className="image-field">
        <span className="field-label">Image or GIF (optional)</span>
        {image && <img className="image-field-preview" src={imageSrc(image)} alt="" />}
        <div className="image-field-actions">
          <label className="secondary-button file-button">
            {uploading ? 'Uploading…' : image ? 'Replace image' : 'Upload image'}
            <input
              type="file"
              accept="image/jpeg,image/png,image/gif,image/webp"
              onChange={(e) => void handleImageChange(e)}
              disabled={uploading || saving}
            />
          </label>
          {image && (
            <button
              type="button"
              className="secondary-button"
              onClick={() => setImage('')}
              disabled={uploading || saving}
            >
              Remove image
            </button>
          )}
        </div>
        <div
          className="paste-zone"
          tabIndex={0}
          role="button"
          aria-label="Paste an image: click here, then press Control V"
        >
          {uploading ? 'Uploading…' : 'Or click here and press Ctrl+V to paste a copied image'}
        </div>
        <span className="image-field-hint">JPEG, PNG, GIF or WebP, up to 10 MB.</span>
      </div>

      {error && <p className="form-error">{error}</p>}

      <div className="form-actions">
        <button type="button" className="secondary-button" onClick={onCancel} disabled={saving}>
          Cancel
        </button>
        <button type="submit" className="primary-button" disabled={saving || uploading}>
          {saving ? 'Saving…' : event ? 'Save changes' : 'Add event'}
        </button>
      </div>
    </form>
  );
}
