import { useMemo, useState, type FormEvent } from 'react';
import { categoriesApi, normalizeKeywords, type Category } from '../api/categories';
import type { CalendarEvent } from '../api/events';
import {
  categoriesOf,
  categoryBackground,
  groupCategories,
  normalizeCategory,
  normalizeGroup,
  readableTextColor,
  sameGroup,
  type CategoryGroup,
} from '../categories';
import { useCloseGuard } from './closeGuard';

type Props = {
  categories: Category[];
  events: CalendarEvent[];
  getAccessToken: () => Promise<string>;
  /** Reload categories and events after a change. */
  onChanged: () => Promise<void>;
  onClose: () => void;
};

type Draft = { name: string; color: string; gradientColor: string | null; middleColor: string | null; keywords: string };

const plural = (n: number) => `${n} event${n === 1 ? '' : 's'}`;

// The group picker's choice that asks for a new group's name.
const NEW_GROUP = '\u0000new';
const GROUP_MAX = 40;

// Category ids in the order the groups show them, for the reorder call.
const flatten = (groups: CategoryGroup<Category>[]) => groups.flatMap((g) => g.categories.map((c) => c.id));

// Starting second color when a gradient is switched on.
const DEFAULT_GRADIENT_END = '#ffffff';

type FillPatch = { color?: string; gradientColor?: string | null; middleColor?: string | null };

type FillPickerProps = {
  label: string;
  color: string;
  gradientColor: string | null;
  middleColor: string | null;
  onChange: (patch: FillPatch) => void;
};

/**
 * One, two or three colors (a gradient through them, left to right), plus a preview of how events will look.
 * + adds a color at the end, × takes the last one away. Stored as color → middleColor → gradientColor.
 */
function FillPicker({ label, color, gradientColor, middleColor, onChange }: FillPickerProps) {
  const middle = gradientColor ? middleColor : null;
  // The colors as shown, left to right, and which stored field each one is.
  const shown: { value: string; field: keyof FillPatch; name: string }[] = [
    { value: color, field: 'color', name: gradientColor ? 'first' : '' },
    ...(middle ? [{ value: middle, field: 'middleColor' as const, name: 'middle' }] : []),
    ...(gradientColor ? [{ value: gradientColor, field: 'gradientColor' as const, name: 'last' }] : []),
  ];
  // + : one color → two (a new end); two → three (the old end becomes the middle, a new end is added).
  const addColor = () =>
    gradientColor ? onChange({ middleColor: gradientColor, gradientColor: DEFAULT_GRADIENT_END }) : onChange({ gradientColor: DEFAULT_GRADIENT_END });
  // × : three → two (the middle becomes the end); two → one.
  const removeColor = () =>
    middle ? onChange({ gradientColor: middle, middleColor: null }) : onChange({ gradientColor: null, middleColor: null });
  const colors = { color, gradientColor, middleColor: middle };
  return (
    <span className="fill-picker">
      {shown.map((c) => (
        <input
          key={c.field}
          type="color"
          value={c.value}
          onChange={(e) => onChange({ [c.field]: e.target.value })}
          aria-label={c.name ? `${label} gradient ${c.name} color` : `${label} color`}
        />
      ))}
      {gradientColor && (
        <button
          type="button"
          className="fill-toggle"
          onClick={removeColor}
          title={middle ? 'Use two colors' : 'Use a single color'}
          aria-label={middle ? `Use two colors for ${label}` : `Use a single color for ${label}`}
        >
          ×
        </button>
      )}
      {!middle && (
        <button
          type="button"
          className="fill-toggle"
          onClick={addColor}
          title={gradientColor ? 'Add a third color' : 'Make it a gradient'}
          aria-label={gradientColor ? `Add a third color to ${label}` : `Make ${label} a gradient`}
        >
          +
        </button>
      )}
      <span
        className="fill-preview"
        style={{ background: categoryBackground(colors), color: readableTextColor(colors) }}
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
  const [newMiddle, setNewMiddle] = useState<string | null>(null);
  const [newKeywords, setNewKeywords] = useState('');
  const [newGroup, setNewGroup] = useState('');
  // Group names being edited, by the group's current name.
  const [groupDrafts, setGroupDrafts] = useState<Record<string, string>>({});
  const [mergeTargets, setMergeTargets] = useState<Record<string, string>>({});
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  // How many events use each category name.
  const counts = useMemo(() => {
    const map = new Map<string, number>();
    for (const e of events) {
      for (const name of categoriesOf(e)) map.set(name, (map.get(name) ?? 0) + 1);
    }
    return map;
  }, [events]);

  // The list as the filter bar shows it: groups in order, categories without a group last.
  const groups = useMemo(() => groupCategories(categories), [categories]);
  const groupNames = groups.filter((g) => g.name).map((g) => g.name);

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
    drafts[c.id] ?? {
      name: c.name,
      color: c.color,
      gradientColor: c.gradientColor ?? null,
      middleColor: c.gradientColor ? (c.middleColor ?? null) : null,
      keywords: c.keywords ?? '',
    };
  const isDirty = (c: Category) => {
    const d = draftFor(c);
    return (
      normalizeCategory(d.name) !== c.name ||
      d.color.toLowerCase() !== c.color.toLowerCase() ||
      (d.gradientColor?.toLowerCase() ?? null) !== (c.gradientColor?.toLowerCase() ?? null) ||
      (d.middleColor?.toLowerCase() ?? null) !== ((c.gradientColor && c.middleColor?.toLowerCase()) || null) ||
      normalizeKeywords(d.keywords) !== (c.keywords ?? '')
    );
  };
  useCloseGuard(
    busy,
    categories.some(isDirty) ||
      groupNames.some((name) => (groupDrafts[name] ?? name) !== name) ||
      [newName, newKeywords, newGroup].some((text) => text.trim() !== ''),
  );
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

    const input = {
      name,
      color: draft.color,
      gradientColor: draft.gradientColor,
      middleColor: (draft.gradientColor && draft.middleColor) || '',
      keywords: normalizeKeywords(draft.keywords),
      group: c.group ?? '',
    };
    if (await run((t) => categoriesApi.update(c.id, input, t))) clearDraft(c.id);
  }

  async function remove(c: Category) {
    const used = counts.get(c.name) ?? 0;
    const note = used ? ` Its ${plural(used)} will be kept, without this category.` : '';
    if (!window.confirm(`Delete ${c.name}?${note}`)) return;
    if (await run((t) => categoriesApi.remove(c.id, t))) clearDraft(c.id);
  }

  // A category moves up or down within its group.
  async function move(groupIndex: number, index: number, by: -1 | 1) {
    const next = groups.map((g) => ({ ...g, categories: [...g.categories] }));
    const list = next[groupIndex].categories;
    const target = index + by;
    if (target < 0 || target >= list.length) return;
    [list[index], list[target]] = [list[target], list[index]];
    await run((t) => categoriesApi.reorder(flatten(next), t));
  }

  // A whole group moves up or down (categories without a group always stay last).
  async function moveGroup(groupIndex: number, by: -1 | 1) {
    const target = groupIndex + by;
    if (target < 0 || target >= groups.length || !groups[target].name || !groups[groupIndex].name) return;
    const next = [...groups];
    [next[groupIndex], next[target]] = [next[target], next[groupIndex]];
    await run((t) => categoriesApi.reorder(flatten(next), t));
  }

  // Put a category in another group (or none): it goes to the end of that group.
  async function changeGroup(c: Category, choice: string) {
    let group = choice;
    if (choice === NEW_GROUP) {
      group = normalizeGroup(window.prompt('Name of the new group (for example “Who it’s for”):') ?? '');
      if (!group) return;
      if (group.length > GROUP_MAX) {
        setError(`Group names can be up to ${GROUP_MAX} characters.`);
        return;
      }
    }
    const existing = groupNames.find((g) => sameGroup(g, group));
    if (existing) group = existing;

    const next = groups
      .map((g) => ({ ...g, categories: g.categories.filter((x) => x.id !== c.id) }))
      .filter((g) => g.categories.length > 0);
    const moved = { ...c, group };
    const target = next.find((g) => (group ? sameGroup(g.name, group) : !g.name));
    if (target) target.categories.push(moved);
    else if (group) {
      // A new group goes after the other groups, before the categories without one.
      const at = next.findIndex((g) => !g.name);
      next.splice(at < 0 ? next.length : at, 0, { name: group, categories: [moved] });
    } else next.push({ name: '', categories: [moved] });

    const input = {
      name: c.name,
      color: c.color,
      gradientColor: c.gradientColor ?? null,
      middleColor: (c.gradientColor && c.middleColor) || '',
      keywords: c.keywords ?? '',
      group,
    };
    await run(async (t) => {
      await categoriesApi.update(c.id, input, t);
      await categoriesApi.reorder(flatten(next), t);
    });
  }

  const groupDraft = (name: string) => groupDrafts[name] ?? name;
  const clearGroupDraft = (name: string) =>
    setGroupDrafts((current) => {
      const next = { ...current };
      delete next[name];
      return next;
    });

  async function renameGroup(name: string) {
    const to = normalizeGroup(groupDraft(name));
    if (!to) {
      setError('A group needs a name. Use “Ungroup” to take its categories out of it.');
      return;
    }
    const other = groupNames.find((g) => g !== name && sameGroup(g, to));
    if (other && !window.confirm(`${other} already exists. Move ${name}’s categories into ${other}?`)) return;
    if (await run((t) => categoriesApi.renameGroup(name, to, t))) clearGroupDraft(name);
  }

  async function ungroup(name: string) {
    if (!window.confirm(`Take every category out of ${name}? The categories themselves are kept.`)) return;
    if (await run((t) => categoriesApi.renameGroup(name, '', t))) clearGroupDraft(name);
  }

  const groupPicker = (value: string, onPick: (choice: string) => void, label: string) => (
    <select className="row-group" value={value} onChange={(e) => onPick(e.target.value)} disabled={busy} aria-label={label}>
      <option value="">No group</option>
      {value && !groupNames.includes(value) && <option value={value}>{value}</option>}
      {groupNames.map((g) => (
        <option key={g} value={g}>
          {g}
        </option>
      ))}
      <option value={NEW_GROUP}>New group…</option>
    </select>
  );

  async function add(e: FormEvent) {
    e.preventDefault();
    const name = normalizeCategory(newName);
    if (!name) return;
    if (name.includes(',')) {
      setError("Category names can't contain commas.");
      return;
    }
    const input = {
      name,
      color: newColor,
      gradientColor: newGradient,
      middleColor: (newGradient && newMiddle) || '',
      keywords: normalizeKeywords(newKeywords),
      group: newGroup,
    };
    if (await run((t) => categoriesApi.create(input, t))) {
      setNewName('');
      setNewColor('#ffffff');
      setNewGradient(null);
      setNewMiddle(null);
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
        Groups: the filter bar shows each group as a heading over its categories, in this order; visitors can tap a
        heading to pick its whole group. Pick a category’s group on its row; categories with no group show last,
        under “More”.
      </p>
      <p className="manager-hint">
        Keywords: when the event bot finds an event, it gives it the first category (in this order) with one of its
        keywords in the event’s title or description. Separate keywords with commas. They match whole words or
        phrases, in any capitalization, so add variations yourself (“queen, queens”).
      </p>

      {groups.map((group, gi) => (
        <section key={group.name || '\u0000none'} className="category-group-admin">
          {group.name ? (
            <div className="category-row group-row">
              <span className="row-move">
                <button
                  type="button"
                  onClick={() => void moveGroup(gi, -1)}
                  disabled={busy || gi === 0}
                  aria-label={`Move group ${group.name} up`}
                >
                  ↑
                </button>
                <button
                  type="button"
                  onClick={() => void moveGroup(gi, 1)}
                  disabled={busy || gi === groups.length - 1 || !groups[gi + 1]?.name}
                  aria-label={`Move group ${group.name} down`}
                >
                  ↓
                </button>
              </span>
              <input
                className="row-name group-name"
                value={groupDraft(group.name)}
                onChange={(e) => setGroupDrafts((d) => ({ ...d, [group.name]: e.target.value }))}
                onKeyDown={(e) => e.key === 'Enter' && groupDraft(group.name) !== group.name && void renameGroup(group.name)}
                maxLength={GROUP_MAX}
                aria-label={`Name of group ${group.name}`}
              />
              <span className="row-count">{group.categories.length} {group.categories.length === 1 ? 'category' : 'categories'}</span>
              {groupDraft(group.name) !== group.name ? (
                <>
                  <button type="button" className="row-button" onClick={() => void renameGroup(group.name)} disabled={busy}>
                    Rename
                  </button>
                  <button type="button" className="row-button quiet" onClick={() => clearGroupDraft(group.name)} disabled={busy}>
                    Undo
                  </button>
                </>
              ) : (
                <button type="button" className="row-button quiet" onClick={() => void ungroup(group.name)} disabled={busy}>
                  Ungroup
                </button>
              )}
            </div>
          ) : (
            groupNames.length > 0 && <h3 className="group-row-plain">No group (shown last, under “More”)</h3>
          )}

          <ol className="category-list">
            {group.categories.map((c, i) => {
              const draft = draftFor(c);
              const dirty = isDirty(c);
              return (
                <li key={c.id} className="category-row">
                  <span className="row-move">
                    <button
                      type="button"
                      onClick={() => void move(gi, i, -1)}
                      disabled={busy || i === 0}
                      aria-label={`Move ${c.name} up`}
                    >
                      ↑
                    </button>
                    <button
                      type="button"
                      onClick={() => void move(gi, i, 1)}
                      disabled={busy || i === group.categories.length - 1}
                      aria-label={`Move ${c.name} down`}
                    >
                      ↓
                    </button>
                  </span>
                  <FillPicker
                    label={c.name}
                    color={draft.color}
                    gradientColor={draft.gradientColor}
                    middleColor={draft.middleColor}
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
                  {groupPicker(group.name, (choice) => void changeGroup(c, choice), `${c.name} group`)}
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
        </section>
      ))}

      <form className="category-row add-row" onSubmit={add}>
        <span className="row-move" />
        <FillPicker
          label="new category"
          color={newColor}
          gradientColor={newGradient}
          middleColor={newMiddle}
          onChange={(patch) => {
            if (patch.color !== undefined) setNewColor(patch.color);
            if (patch.gradientColor !== undefined) setNewGradient(patch.gradientColor);
            if (patch.middleColor !== undefined) setNewMiddle(patch.middleColor);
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
        {groupPicker(
          newGroup,
          (choice) => {
            if (choice !== NEW_GROUP) return setNewGroup(choice);
            const name = normalizeGroup(window.prompt('Name of the new group:') ?? '').slice(0, GROUP_MAX);
            if (name) setNewGroup(name);
          },
          'New category group',
        )}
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
                onClick={() => void run((t) => categoriesApi.create({ name, color: '#ffffff', gradientColor: null, middleColor: '', keywords: '', group: '' }, t))}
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
