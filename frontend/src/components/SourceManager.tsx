import { useEffect, useState, type FormEvent } from 'react';
import type { Category } from '../api/categories';
import { isWebUrl, normalizeLocation } from '../api/locations';
import { sourcesApi, type Source, type SourceInput } from '../api/sources';
import { AutoCategories } from './AutoCategories';

type Props = {
  /** The managed category list, in display order. */
  categories: Category[];
  getAccessToken: () => Promise<string>;
  onClose: () => void;
};

const EMPTY: SourceInput = { name: '', url: '', categories: [] };

/** Admin: pages the event bot reads that list events at many venues, like Seattle Area Punk Shows. */
export function SourceManager({ categories, getAccessToken, onClose }: Props) {
  const [sources, setSources] = useState<Source[] | null>(null);
  const [drafts, setDrafts] = useState<Record<number, SourceInput>>({});
  const [newSource, setNewSource] = useState<SourceInput>(EMPTY);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    let cancelled = false;
    getAccessToken()
      .then((token) => sourcesApi.list(token))
      .then((list) => !cancelled && setSources(list))
      .catch((err) => !cancelled && setError(err instanceof Error ? err.message : "Couldn't load the sources."));
    return () => {
      cancelled = true;
    };
  }, [getAccessToken]);

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => e.key === 'Escape' && !busy && onClose();
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [busy, onClose]);

  async function run(action: (token: string) => Promise<unknown>) {
    setBusy(true);
    setError(null);
    try {
      const token = await getAccessToken();
      await action(token);
      setSources(await sourcesApi.list(token));
      return true;
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Something went wrong.');
      return false;
    } finally {
      setBusy(false);
    }
  }

  const draftFor = (s: Source): SourceInput => drafts[s.id] ?? { name: s.name, url: s.url, categories: s.categories };
  const isDirty = (s: Source) => {
    const d = draftFor(s);
    return normalizeLocation(d.name) !== s.name || d.url.trim() !== s.url || d.categories.join() !== s.categories.join();
  };
  const setDraft = (s: Source, patch: Partial<SourceInput>) =>
    setDrafts((current) => ({ ...current, [s.id]: { ...draftFor(s), ...patch } }));
  const clearDraft = (id: number) =>
    setDrafts((current) => {
      const next = { ...current };
      delete next[id];
      return next;
    });

  /** The draft tidied for the API, or null (with the problem shown) when something's missing. */
  function ready(d: SourceInput): SourceInput | null {
    const input = { name: normalizeLocation(d.name), url: d.url.trim(), categories: d.categories };
    if (!input.name) setError('A source needs a name.');
    else if (!isWebUrl(input.url)) setError('The page must start with http:// or https://.');
    else return input;
    return null;
  }

  async function save(s: Source) {
    const input = ready(draftFor(s));
    if (input && (await run((t) => sourcesApi.update(s.id, input, t)))) clearDraft(s.id);
  }

  async function remove(s: Source) {
    if (!window.confirm(`Delete ${s.name}? The bot stops reading it. Events already found there stay.`)) return;
    if (await run((t) => sourcesApi.remove(s.id, t))) clearDraft(s.id);
  }

  async function add(e: FormEvent) {
    e.preventDefault();
    const input = ready(newSource);
    if (input && (await run((t) => sourcesApi.create(input, t)))) setNewSource(EMPTY);
  }

  return (
    <div className="category-manager source-manager event-form">
      <h2>Sources</h2>
      <p className="manager-hint">
        Pages the bot reads that list events at many venues. Each event keeps its own venue, and what the bot finds
        waits in To review. Visitors don’t see this list. Auto categories are added when you review an event found
        there, and you can take them off that event.
      </p>

      {sources === null && !error && <p className="empty-state">Loading…</p>}
      <ol className="category-list">
        {sources?.map((s) => {
          const draft = draftFor(s);
          const dirty = isDirty(s);
          return (
            <li key={s.id} className="source-row">
              <input
                value={draft.name}
                onChange={(e) => setDraft(s, { name: e.target.value })}
                onKeyDown={(e) => e.key === 'Enter' && dirty && void save(s)}
                maxLength={100}
                aria-label="Source name"
              />
              <span className="location-link">
                <input
                  value={draft.url}
                  onChange={(e) => setDraft(s, { url: e.target.value })}
                  onKeyDown={(e) => e.key === 'Enter' && dirty && void save(s)}
                  maxLength={500}
                  placeholder="https://…"
                  aria-label={`${s.name} page`}
                />
                {isWebUrl(s.url) && (
                  <a href={s.url} target="_blank" rel="noopener noreferrer" title="Open page" aria-label={`Open ${s.name}`}>
                    ↗
                  </a>
                )}
              </span>
              <span className="location-actions">
                {dirty ? (
                  <>
                    <button type="button" className="row-button" onClick={() => void save(s)} disabled={busy}>
                      Save
                    </button>
                    <button type="button" className="row-button quiet" onClick={() => clearDraft(s.id)} disabled={busy}>
                      Undo
                    </button>
                  </>
                ) : (
                  <button type="button" className="row-button danger" onClick={() => void remove(s)} disabled={busy}>
                    Delete
                  </button>
                )}
              </span>
              <AutoCategories
                categories={categories}
                names={draft.categories}
                onPick={(names) => setDraft(s, { categories: names })}
                label={`${s.name} auto categories`}
              />
            </li>
          );
        })}
      </ol>

      <form className="source-row add-row" onSubmit={add}>
        <input
          value={newSource.name}
          onChange={(e) => setNewSource((d) => ({ ...d, name: e.target.value }))}
          placeholder="New source"
          maxLength={100}
          aria-label="New source name"
        />
        <span className="location-link">
          <input
            value={newSource.url}
            onChange={(e) => setNewSource((d) => ({ ...d, url: e.target.value }))}
            placeholder="https://…"
            maxLength={500}
            aria-label="New source page"
          />
        </span>
        <span className="location-actions">
          <button type="submit" className="row-button" disabled={busy || !normalizeLocation(newSource.name) || !newSource.url.trim()}>
            Add
          </button>
        </span>
        <AutoCategories
          categories={categories}
          names={newSource.categories}
          onPick={(names) => setNewSource((d) => ({ ...d, categories: names }))}
          label="New source auto categories"
        />
      </form>

      {error && <p className="form-error">{error}</p>}

      <div className="form-actions">
        <button type="button" className="primary-button" onClick={onClose} disabled={busy}>
          Done
        </button>
      </div>
    </div>
  );
}
