import { useEffect, useMemo, useState, type FormEvent } from 'react';
import { categoriesApi, normalizeKeywords, type Category } from '../api/categories';
import type { CalendarEvent } from '../api/events';
import { categoriesOf, categoryBackground, normalizeCategory, readableTextColor } from '../categories';

type Props = {
  categories: Category[];
  events: CalendarEvent[];
  getAccessToken: () => Promise<string>;
  /** Reload categories and events after a change. */
  onChanged: () => Promise<void>;
  onClose: () => void;
};

type Draft = { name: string; color: string; gradientColor: string | null; keywords: string };

const plural = (n: number) => `${n} event${n === 1 ? '' : 's'}`;

// Starting second color when a gradient is switched on.
const DEFAULT_GRADIENT_END = '#ffffff';

type FillPickerProps = {
  label: string;
  color: string;
  gradientColor: string | null;
  onChange: (patch: { color?: string; gradientColor?: string | null }) => void;
};

/** One color, or two for a gradient, plus a preview of how events will look. */
function FillPicker({ label, color, gradientColor, onChange }: FillPickerProps) {
  return (
    <span className="fill-picker">
      <input
        type="color"
        value={color}
        onChange={(e) => onChange({ color: e.target.value })}
        aria-label={gradientColor ? `${label} gradient start color` : `${label} color`}
      />
      {gradientColor ? (
        <>
          <input
            type="color"
            value={gradientColor}
            onChange={(e) => onChange({ gradientColor: e.target.value })}
            aria-label={`${label} gradient end color`}
          />
          <button
            type="button"
            className="fill-toggle"
            onClick={() => onChange({ gradientColor: null })}
            title="Use a single color"
            aria-label={`Use a single color for ${label}`}
          >
            ×
          </button>
        </>
      ) : (
        <button
          type="button"
          className="fill-toggle"
          onClick={() => onChange({ gradientColor: DEFAULT_GRADIENT_END })}
          title="Make it a gradient"
          aria-label={`Make ${label} a gradient`}
        >
          +
        </button>
      )}
      <span
        className="fill-preview"
        style={{
          background: categoryBackground({ color, gradientColor }),
          color: readableTextColor({ color, gradientColor }),
        }}
        aria-hidden="true"
      >
        Aa
      </span>
    </span>
  );
}

export function CategoryManager({ categories, events, getAccessToken, onChanged, onClose }: Props) {
  const [drafts, setDrafts] = useState<Record<number, Draft>>({});
  const [newName, setNewName] = useState('');
  const [newColor, setNewColor] = useState('#ffffff');
  const [newGradient, setNewGradient] = useState<string | null>(null);
  const [newKeywords, setNewKeywords] = useState('');
  const [mergeTargets, setMergeTargets] = useState<Record<string, string>>({});
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => e.key === 'Escape' && !busy && onClose();
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [busy, onClose]);

  // How many events use each category name.
  const counts = useMemo(() => {
    const map = new Map<string, number>();
    for (const e of events) {
      for (const name of categoriesOf(e)) map.set(name, (map.get(name) ?? 0) + 1);
    }
    return map;
  }, [events]);

  // Categories used by events that aren't in the list (e.g. an old "ARTS").
  const strays = useMemo(() => {
    const listed = new Set(categories.map((c) => c.name));
    return [...counts.entries()].filter(([name]) => !listed.has(name)).sort(([a], [b]) => a.localeCompare(b));
  }, [categories, counts]);

  async function run(action: (token: string) => Promise<unknown>) {
    setBusy(true);
    setError(null);
    try {
      await action(await getAccessToken());
      await onChanged();
      return true;
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Something went wrong.');
      return false;
    } finally {
      setBusy(false);
    }
  }

  const draftFor = (c: Category): Draft =>
    drafts[c.id] ?? { name: c.name, color: c.color, gradientColor: c.gradientColor ?? null, keywords: c.keywords ?? '' };
  const isDirty = (c: Category) => {
    const d = draftFor(c);
    return (
      normalizeCategory(d.name) !== c.name ||
      d.color.toLowerCase() !== c.color.toLowerCase() ||
      (d.gradientColor?.toLowerCase() ?? null) !== (c.gradientColor?.toLowerCase() ?? null) ||
      normalizeKeywords(d.keywords) !== (c.keywords ?? '')
    );
  };
  const setDraft = (c: Category, patch: Partial<Draft>) =>
    setDrafts((current) => ({ ...current, [c.id]: { ...draftFor(c), ...patch } }));
  const clearDraft = (id: number) =>
    setDrafts((current) => {
      const next = { ...current };
      delete next[id];
      return next;
    });

  async function save(c: Category) {
    const draft = draftFor(c);
    const name = normalizeCategory(draft.name);
    if (!name) {
      setError('A category needs a name.');
      return;
    }
    if (name.includes(',')) {
      setError("Category names can't contain commas.");
      return;
    }

    const existing = categories.find((other) => other.id !== c.id && other.name === name);
    if (existing) {
      const ok = window.confirm(
        `${name} already exists. Merge ${c.name} into ${name}? Its ${plural(counts.get(c.name) ?? 0)} will move to ${name}.`,
      );
      if (ok && (await run((t) => categoriesApi.merge(c.name, existing.id, t)))) clearDraft(c.id);
      return;
    }

    const input = { name, color: draft.color, gradientColor: draft.gradientColor, keywords: normalizeKeywords(draft.keywords) };
    if (await run((t) => categoriesApi.update(c.id, input, t))) clearDraft(c.id);
  }

  async function remove(c: Category) {
    const used = counts.get(c.name) ?? 0;
    const note = used ? ` Its ${plural(used)} will be kept, without this category.` : '';
    if (!window.confirm(`Delete ${c.name}?${note}`)) return;
    if (await run((t) => categoriesApi.remove(c.id, t))) clearDraft(c.id);
  }

  async function move(index: number, by: -1 | 1) {
    const ids = categories.map((c) => c.id);
    const target = index + by;
    if (target < 0 || target >= ids.length) return;
    [ids[index], ids[target]] = [ids[target], ids[index]];
    await run((t) => categoriesApi.reorder(ids, t));
  }

  async function add(e: FormEvent) {
    e.preventDefault();
    const name = normalizeCategory(newName);
    if (!name) return;
    if (name.includes(',')) {
      setError("Category names can't contain commas.");
      return;
    }
    const input = { name, color: newColor, gradientColor: newGradient, keywords: normalizeKeywords(newKeywords) };
    if (await run((t) => categoriesApi.create(input, t))) {
      setNewName('');
      setNewColor('#ffffff');
      setNewGradient(null);
      setNewKeywords('');
    }
  }

  async function mergeStray(name: string) {
    const into = categories.find((c) => String(c.id) === mergeTargets[name]);
    if (!into) {
      setError(`Pick a category to move ${name} into.`);
      return;
    }
    await run((t) => categoriesApi.merge(name, into.id, t));
  }

  return (
    <div className="category-manager categories-panel event-form">
      <h2>Categories</h2>
      <p className="manager-hint">
        These show in the filter bar in this order, and color their events on the calendar. Press + next to a
        color to make it a gradient. Renaming a category renames it on its events too.
      </p>
      <p className="manager-hint">
        Keywords: when the event bot finds an event, it gives it the first category (in this order) with one of its
        keywords in the event’s title or description. Separate keywords with commas. They match whole words or
        phrases, in any capitalization, so add variations yourself (“queen, queens”).
      </p>

      <ol className="category-list">
        {categories.map((c, i) => {
          const draft = draftFor(c);
          const dirty = isDirty(c);
          return (
            <li key={c.id} className="category-row">
              <span className="row-move">
                <button type="button" onClick={() => void move(i, -1)} disabled={busy || i === 0} aria-label={`Move ${c.name} up`}>
                  ↑
                </button>
                <button
                  type="button"
                  onClick={() => void move(i, 1)}
                  disabled={busy || i === categories.length - 1}
                  aria-label={`Move ${c.name} down`}
                >
                  ↓
                </button>
              </span>
              <FillPicker
                label={c.name}
                color={draft.color}
                gradientColor={draft.gradientColor}
                onChange={(patch) => setDraft(c, patch)}
              />
              <input
                className="row-name"
                value={draft.name}
                onChange={(e) => setDraft(c, { name: e.target.value })}
                onKeyDown={(e) => e.key === 'Enter' && dirty && void save(c)}
                maxLength={50}
                aria-label="Category name"
              />
              <span className="row-count">{counts.get(c.name) ?? 0}</span>
              <input
                className="row-keywords"
                value={draft.keywords}
                onChange={(e) => setDraft(c, { keywords: e.target.value })}
                onKeyDown={(e) => e.key === 'Enter' && dirty && void save(c)}
                maxLength={1000}
                placeholder="Keywords, separated by commas"
                aria-label={`${c.name} keywords`}
              />
              {dirty ? (
                <>
                  <button type="button" className="row-button" onClick={() => void save(c)} disabled={busy}>
                    Save
                  </button>
                  <button type="button" className="row-button quiet" onClick={() => clearDraft(c.id)} disabled={busy}>
                    Undo
                  </button>
                </>
              ) : (
                <button type="button" className="row-button danger" onClick={() => void remove(c)} disabled={busy}>
                  Delete
                </button>
              )}
            </li>
          );
        })}
      </ol>

      <form className="category-row add-row" onSubmit={add}>
        <span className="row-move" />
        <FillPicker
          label="new category"
          color={newColor}
          gradientColor={newGradient}
          onChange={(patch) => {
            if (patch.color !== undefined) setNewColor(patch.color);
            if (patch.gradientColor !== undefined) setNewGradient(patch.gradientColor);
          }}
        />
        <input
          className="row-name"
          value={newName}
          onChange={(e) => setNewName(e.target.value)}
          placeholder="New category"
          maxLength={50}
          aria-label="New category name"
        />
        <input
          className="row-keywords"
          value={newKeywords}
          onChange={(e) => setNewKeywords(e.target.value)}
          placeholder="Keywords, separated by commas"
          maxLength={1000}
          aria-label="New category keywords"
        />
        <button type="submit" className="row-button" disabled={busy || !normalizeCategory(newName)}>
          Add
        </button>
      </form>

      {strays.length > 0 && (
        <div className="stray-section">
          <h3>Not in the list</h3>
          <p className="manager-hint">
            Some events use these names. Add them to the list, or move their events into an existing category.
          </p>
          {strays.map(([name, count]) => (
            <div key={name} className="category-row">
              <span className="row-name stray-name">
                {name} <span className="row-count">{plural(count)}</span>
              </span>
              <button
                type="button"
                className="row-button"
                onClick={() => void run((t) => categoriesApi.create({ name, color: '#ffffff', gradientColor: null, keywords: '' }, t))}
                disabled={busy}
              >
                Add to list
              </button>
              <select
                value={mergeTargets[name] ?? ''}
                onChange={(e) => setMergeTargets((m) => ({ ...m, [name]: e.target.value }))}
                aria-label={`Move ${name} events into`}
              >
                <option value="">Move into…</option>
                {categories.map((c) => (
                  <option key={c.id} value={c.id}>
                    {c.name}
                  </option>
                ))}
              </select>
              <button
                type="button"
                className="row-button"
                onClick={() => void mergeStray(name)}
                disabled={busy || !mergeTargets[name]}
              >
                Move
              </button>
            </div>
          ))}
        </div>
      )}

      {error && <p className="form-error">{error}</p>}

      <div className="form-actions">
        <button type="button" className="primary-button" onClick={onClose} disabled={busy}>
          Done
        </button>
      </div>
    </div>
  );
}
