import { useEffect, useMemo, useState, type FormEvent, type KeyboardEvent as ReactKeyboardEvent } from 'react';
import type { Category } from '../api/categories';
import type { CalendarEvent } from '../api/events';
import { isWebUrl, locationsApi, normalizeInstagram, normalizeLocation, sameLocation, type Location } from '../api/locations';
import { neighborhoodsApi, type Neighborhood } from '../api/neighborhoods';
import { categoryBackground, readableTextColor } from '../categories';

type Props = {
  locations: Location[];
  /** The managed category list, in display order. */
  categories: Category[];
  events: CalendarEvent[];
  getAccessToken: () => Promise<string>;
  /** Reload locations and events after a change. */
  onChanged: () => Promise<void>;
  onClose: () => void;
};

type Draft = {
  name: string;
  address: string;
  url: string;
  eventsUrl: string;
  instagram: string;
  neighborhood: string;
  categories: string[];
};

const plural = (n: number) => `${n} event${n === 1 ? '' : 's'}`;
const EMPTY: Draft = { name: '', address: '', url: '', eventsUrl: '', instagram: '', neighborhood: '', categories: [] };
const NEIGHBORHOOD_MAX = 60;
// Same limit as the API (EventCategories.MaxPerEvent).
const CATEGORIES_MAX = 12;

export function LocationManager({ locations, categories, events, getAccessToken, onChanged, onClose }: Props) {
  const [drafts, setDrafts] = useState<Record<number, Draft>>({});
  const [newLocation, setNewLocation] = useState<Draft>(EMPTY);
  const [mergeTargets, setMergeTargets] = useState<Record<string, string>>({});
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  // The neighborhoods list (read from the API here, since only this panel uses it), names being edited, a new one.
  const [neighborhoods, setNeighborhoods] = useState<Neighborhood[]>([]);
  const [neighborhoodDrafts, setNeighborhoodDrafts] = useState<Record<number, string>>({});
  const [newNeighborhood, setNewNeighborhood] = useState('');

  useEffect(() => {
    let cancelled = false;
    neighborhoodsApi
      .list()
      .then((list) => !cancelled && setNeighborhoods(list))
      .catch(() => !cancelled && setError("Couldn't load the neighborhoods."));
    return () => {
      cancelled = true;
    };
  }, []);

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => e.key === 'Escape' && !busy && onClose();
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [busy, onClose]);

  const countFor = (name: string) => events.filter((e) => sameLocation(e.location, name)).length;

  // Locations typed on events that aren't in the list, with how many events use each.
  const strays = useMemo(() => {
    const map = new Map<string, number>();
    for (const e of events) {
      const name = normalizeLocation(e.location);
      if (!name || locations.some((l) => sameLocation(l.name, name))) continue;
      const key = [...map.keys()].find((k) => sameLocation(k, name)) ?? name;
      map.set(key, (map.get(key) ?? 0) + 1);
    }
    return [...map.entries()].sort(([a], [b]) => a.localeCompare(b));
  }, [events, locations]);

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

  const draftFor = (l: Location): Draft =>
    drafts[l.id] ?? {
      name: l.name,
      address: l.address,
      url: l.url,
      eventsUrl: l.eventsUrl,
      instagram: l.instagram ?? '',
      neighborhood: l.neighborhood ?? '',
      categories: l.categories ?? [],
    };
  const isDirty = (l: Location) => {
    const d = draftFor(l);
    return (
      normalizeLocation(d.name) !== l.name ||
      d.address.trim() !== l.address ||
      d.url.trim() !== l.url ||
      d.eventsUrl.trim() !== l.eventsUrl ||
      (normalizeInstagram(d.instagram) ?? d.instagram) !== (l.instagram ?? '') ||
      d.neighborhood !== (l.neighborhood ?? '') ||
      d.categories.join() !== (l.categories ?? []).join()
    );
  };
  const setDraft = (l: Location, patch: Partial<Draft>) =>
    setDrafts((current) => ({ ...current, [l.id]: { ...draftFor(l), ...patch } }));
  const clearDraft = (id: number) =>
    setDrafts((current) => {
      const next = { ...current };
      delete next[id];
      return next;
    });

  /** Checks a draft before sending it; returns an error message or null. */
  function problemWith(d: Draft) {
    if (!normalizeLocation(d.name)) return 'A location needs a name.';
    if (d.url.trim() && !isWebUrl(d.url)) return 'Links must start with http:// or https://.';
    if (d.eventsUrl.trim() && !isWebUrl(d.eventsUrl)) return 'Events pages must start with http:// or https://.';
    if (/instagram\.com/i.test(d.eventsUrl)) {
      return 'Put Instagram accounts in the Instagram box, not as an events page.';
    }
    if (normalizeInstagram(d.instagram) === null) return 'Instagram must be an account name like ponyseattle.';
    return null;
  }

  async function save(l: Location) {
    const draft = draftFor(l);
    const problem = problemWith(draft);
    if (problem) {
      setError(problem);
      return;
    }

    const name = normalizeLocation(draft.name);
    const existing = locations.find((other) => other.id !== l.id && sameLocation(other.name, name));
    if (existing) {
      const ok = window.confirm(
        `${existing.name} already exists. Merge ${l.name} into ${existing.name}? Its ${plural(countFor(l.name))} will move to ${existing.name}.`,
      );
      if (ok && (await run((t) => locationsApi.merge(l.name, existing.id, t)))) clearDraft(l.id);
      return;
    }

    const input = {
      name,
      address: draft.address.trim(),
      url: draft.url.trim(),
      eventsUrl: draft.eventsUrl.trim(),
      instagram: normalizeInstagram(draft.instagram) ?? '',
      neighborhood: draft.neighborhood,
      categories: draft.categories,
    };
    if (await run((t) => locationsApi.update(l.id, input, t))) clearDraft(l.id);
  }

  async function remove(l: Location) {
    const used = countFor(l.name);
    const note = used ? ` Its ${plural(used)} will keep "${l.name}" as plain text.` : '';
    if (!window.confirm(`Delete ${l.name}?${note}`)) return;
    if (await run((t) => locationsApi.remove(l.id, t))) clearDraft(l.id);
  }

  async function add(e: FormEvent) {
    e.preventDefault();
    const problem = problemWith(newLocation);
    if (problem) {
      setError(problem);
      return;
    }
    const input = {
      name: normalizeLocation(newLocation.name),
      address: newLocation.address.trim(),
      url: newLocation.url.trim(),
      eventsUrl: newLocation.eventsUrl.trim(),
      instagram: normalizeInstagram(newLocation.instagram) ?? '',
      neighborhood: newLocation.neighborhood,
      categories: newLocation.categories,
    };
    if (await run((t) => locationsApi.create(input, t))) setNewLocation(EMPTY);
  }

  // ── Neighborhoods ──
  const inNeighborhood = (name: string) => locations.filter((l) => sameLocation(l.neighborhood ?? '', name)).length;
  const neighborhoodDraft = (n: Neighborhood) => neighborhoodDrafts[n.id] ?? n.name;
  const clearNeighborhoodDraft = (id: number) =>
    setNeighborhoodDrafts((current) => {
      const next = { ...current };
      delete next[id];
      return next;
    });

  // Neighborhood changes also reload the list (and locations, which follow a rename or delete).
  async function runNeighborhoods(action: (token: string) => Promise<unknown>) {
    const ok = await run(async (t) => {
      await action(t);
      setNeighborhoods(await neighborhoodsApi.list());
    });
    return ok;
  }

  async function addNeighborhood(e: FormEvent) {
    e.preventDefault();
    const name = normalizeLocation(newNeighborhood);
    if (!name) return;
    if (neighborhoods.some((n) => sameLocation(n.name, name))) {
      setError(`There's already a neighborhood called ${name}.`);
      return;
    }
    if (await runNeighborhoods((t) => neighborhoodsApi.create(name, t))) setNewNeighborhood('');
  }

  async function renameNeighborhood(n: Neighborhood) {
    const name = normalizeLocation(neighborhoodDraft(n));
    if (!name) {
      setError('A neighborhood needs a name.');
      return;
    }
    if (await runNeighborhoods((t) => neighborhoodsApi.update(n.id, name, t))) clearNeighborhoodDraft(n.id);
  }

  async function removeNeighborhood(n: Neighborhood) {
    const used = inNeighborhood(n.name);
    const note = used ? ` ${used} location${used === 1 ? '' : 's'} will be kept, without a neighborhood.` : '';
    if (!window.confirm(`Delete ${n.name}?${note}`)) return;
    if (await runNeighborhoods((t) => neighborhoodsApi.remove(n.id, t))) clearNeighborhoodDraft(n.id);
  }

  // A neighborhood picker: the list, plus a location's own value if it isn't listed any more.
  const neighborhoodPicker = (value: string, onPick: (name: string) => void, label: string) => (
    <select value={value} onChange={(e) => onPick(e.target.value)} aria-label={label}>
      <option value="">None</option>
      {value && !neighborhoods.some((n) => n.name === value) && <option value={value}>{value} (not in list)</option>}
      {neighborhoods.map((n) => (
        <option key={n.id} value={n.name}>
          {n.name}
        </option>
      ))}
    </select>
  );

  // The categories a location adds to its events: a tag for each (click to take it off) and a list to add more.
  const categoryPicker = (names: string[], onPick: (names: string[]) => void, label: string) => (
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

  async function mergeStray(name: string) {
    const into = locations.find((l) => String(l.id) === mergeTargets[name]);
    if (!into) {
      setError(`Pick a location to move ${name} into.`);
      return;
    }
    await run((t) => locationsApi.merge(name, into.id, t));
  }

  return (
    <div className="category-manager location-manager event-form">
      <h2>Locations</h2>
      <p className="manager-hint">
        Events pick their location from this list. The link is shown to visitors (Instagram, website…). The events
        page is a web page listing upcoming events, and Instagram is an account whose recent posts the bot reads
        (business or creator accounts that aren’t age-restricted). The bot checks both when you press Check now.
        Renaming a location renames it on its events too. Auto categories are added when you pick the location for an
        event (or review one the bot found there), and you can take them off that event. Events already on the
        calendar don’t change.
      </p>

      <div className="location-row location-head" aria-hidden="true">
        <span>Name</span>
        <span>Address (optional)</span>
        <span>Neighborhood</span>
        <span>Link (optional)</span>
        <span>Events page (bot)</span>
        <span>Instagram (bot)</span>
        <span className="row-count">Events</span>
        <span />
      </div>

      <ol className="category-list">
        {locations.map((l) => {
          const draft = draftFor(l);
          const dirty = isDirty(l);
          const onEnter = (e: ReactKeyboardEvent) => e.key === 'Enter' && dirty && void save(l);
          return (
            <li key={l.id} className="location-row">
              <input
                value={draft.name}
                onChange={(e) => setDraft(l, { name: e.target.value })}
                onKeyDown={onEnter}
                maxLength={100}
                aria-label="Location name"
              />
              <input
                value={draft.address}
                onChange={(e) => setDraft(l, { address: e.target.value })}
                onKeyDown={onEnter}
                maxLength={300}
                placeholder="Address"
                aria-label={`${l.name} address`}
              />
              {neighborhoodPicker(draft.neighborhood, (name) => setDraft(l, { neighborhood: name }), `${l.name} neighborhood`)}
              <span className="location-link">
                <input
                  value={draft.url}
                  onChange={(e) => setDraft(l, { url: e.target.value })}
                  onKeyDown={onEnter}
                  maxLength={500}
                  placeholder="https://…"
                  aria-label={`${l.name} link`}
                />
                {l.url && isWebUrl(l.url) && (
                  <a href={l.url} target="_blank" rel="noopener noreferrer" title="Open link" aria-label={`Open ${l.name} link`}>
                    ↗
                  </a>
                )}
              </span>
              <span className="location-link">
                <input
                  value={draft.eventsUrl}
                  onChange={(e) => setDraft(l, { eventsUrl: e.target.value })}
                  onKeyDown={onEnter}
                  maxLength={500}
                  placeholder="https://…/events"
                  aria-label={`${l.name} events page`}
                />
                {l.eventsUrl && isWebUrl(l.eventsUrl) && (
                  <a
                    href={l.eventsUrl}
                    target="_blank"
                    rel="noopener noreferrer"
                    title="Open events page"
                    aria-label={`Open ${l.name} events page`}
                  >
                    ↗
                  </a>
                )}
              </span>
              <span className="location-link">
                <input
                  value={draft.instagram}
                  onChange={(e) => setDraft(l, { instagram: e.target.value })}
                  onKeyDown={onEnter}
                  maxLength={100}
                  placeholder="account"
                  aria-label={`${l.name} Instagram account`}
                />
                {l.instagram && (
                  <a
                    href={`https://www.instagram.com/${l.instagram}/`}
                    target="_blank"
                    rel="noopener noreferrer"
                    title="Open on Instagram"
                    aria-label={`Open ${l.name} on Instagram`}
                  >
                    ↗
                  </a>
                )}
              </span>
              <span className="row-count">{countFor(l.name)}</span>
              <span className="location-actions">
                {dirty ? (
                  <>
                    <button type="button" className="row-button" onClick={() => void save(l)} disabled={busy}>
                      Save
                    </button>
                    <button type="button" className="row-button quiet" onClick={() => clearDraft(l.id)} disabled={busy}>
                      Undo
                    </button>
                  </>
                ) : (
                  <button type="button" className="row-button danger" onClick={() => void remove(l)} disabled={busy}>
                    Delete
                  </button>
                )}
              </span>
              {categoryPicker(draft.categories, (names) => setDraft(l, { categories: names }), `${l.name} auto categories`)}
            </li>
          );
        })}
      </ol>

      <form className="location-row add-row" onSubmit={add}>
        <input
          value={newLocation.name}
          onChange={(e) => setNewLocation((d) => ({ ...d, name: e.target.value }))}
          placeholder="New location"
          maxLength={100}
          aria-label="New location name"
        />
        <input
          value={newLocation.address}
          onChange={(e) => setNewLocation((d) => ({ ...d, address: e.target.value }))}
          placeholder="Address"
          maxLength={300}
          aria-label="New location address"
        />
        {neighborhoodPicker(
          newLocation.neighborhood,
          (name) => setNewLocation((d) => ({ ...d, neighborhood: name })),
          'New location neighborhood',
        )}
        <span className="location-link">
          <input
            value={newLocation.url}
            onChange={(e) => setNewLocation((d) => ({ ...d, url: e.target.value }))}
            placeholder="https://…"
            maxLength={500}
            aria-label="New location link"
          />
        </span>
        <span className="location-link">
          <input
            value={newLocation.eventsUrl}
            onChange={(e) => setNewLocation((d) => ({ ...d, eventsUrl: e.target.value }))}
            placeholder="https://…/events"
            maxLength={500}
            aria-label="New location events page"
          />
        </span>
        <span className="location-link">
          <input
            value={newLocation.instagram}
            onChange={(e) => setNewLocation((d) => ({ ...d, instagram: e.target.value }))}
            placeholder="account"
            maxLength={100}
            aria-label="New location Instagram account"
          />
        </span>
        <span className="row-count" />
        <span className="location-actions">
          <button type="submit" className="row-button" disabled={busy || !normalizeLocation(newLocation.name)}>
            Add
          </button>
        </span>
        {categoryPicker(
          newLocation.categories,
          (names) => setNewLocation((d) => ({ ...d, categories: names })),
          'New location auto categories',
        )}
      </form>

      <div className="neighborhood-section">
        <h3>Neighborhoods</h3>
        <p className="manager-hint">
          The neighborhoods a location can be in (pick one on its row above). Visitors don’t see these yet. Renaming a
          neighborhood renames it on its locations; deleting one leaves its locations without a neighborhood.
        </p>
        <ul className="neighborhood-list">
          {neighborhoods.map((n) => {
            const draft = neighborhoodDraft(n);
            const dirty = normalizeLocation(draft) !== n.name;
            return (
              <li key={n.id} className="category-row neighborhood-row">
                <input
                  className="row-name"
                  value={draft}
                  onChange={(e) => setNeighborhoodDrafts((d) => ({ ...d, [n.id]: e.target.value }))}
                  onKeyDown={(e) => e.key === 'Enter' && dirty && void renameNeighborhood(n)}
                  maxLength={NEIGHBORHOOD_MAX}
                  aria-label={`Neighborhood ${n.name}`}
                />
                <span className="row-count" title="Locations in this neighborhood">
                  {inNeighborhood(n.name)}
                </span>
                {dirty ? (
                  <>
                    <button type="button" className="row-button" onClick={() => void renameNeighborhood(n)} disabled={busy}>
                      Save
                    </button>
                    <button type="button" className="row-button quiet" onClick={() => clearNeighborhoodDraft(n.id)} disabled={busy}>
                      Undo
                    </button>
                  </>
                ) : (
                  <button type="button" className="row-button danger" onClick={() => void removeNeighborhood(n)} disabled={busy}>
                    Delete
                  </button>
                )}
              </li>
            );
          })}
        </ul>
        <form className="category-row neighborhood-row add-row" onSubmit={addNeighborhood}>
          <input
            className="row-name"
            value={newNeighborhood}
            onChange={(e) => setNewNeighborhood(e.target.value)}
            placeholder="New neighborhood"
            maxLength={NEIGHBORHOOD_MAX}
            aria-label="New neighborhood name"
          />
          <button type="submit" className="row-button" disabled={busy || !normalizeLocation(newNeighborhood)}>
            Add
          </button>
        </form>
      </div>

      {strays.length > 0 && (
        <div className="stray-section">
          <h3>Not in the list</h3>
          <p className="manager-hint">
            Some events have these locations typed in. Add them to the list, or move their events to a listed location.
          </p>
          {strays.map(([name, count]) => (
            <div key={name} className="category-row">
              <span className="row-name stray-name">
                {name} <span className="row-count">{plural(count)}</span>
              </span>
              <button
                type="button"
                className="row-button"
                onClick={() => void run((t) => locationsApi.create({ name, address: '', url: '', eventsUrl: '', instagram: '', neighborhood: '', categories: [] }, t))}
                disabled={busy}
              >
                Add to list
              </button>
              <select
                value={mergeTargets[name] ?? ''}
                onChange={(e) => setMergeTargets((m) => ({ ...m, [name]: e.target.value }))}
                aria-label={`Move ${name} events to`}
              >
                <option value="">Move to…</option>
                {locations.map((l) => (
                  <option key={l.id} value={l.id}>
                    {l.name}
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
