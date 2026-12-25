import { useEffect, useState, type FormEvent } from 'react';
import { taglinesApi, type Tagline } from '../api/taglines';

type Props = {
  taglines: Tagline[];
  getAccessToken: () => Promise<string>;
  /** Reload the taglines after a change. */
  onChanged: () => Promise<void>;
  onClose: () => void;
};

const MAX = 200;
const tidy = (text: string) => text.trim().split(/\s+/).filter(Boolean).join(' ');

/** Admin: the taglines under the banner title. Visitors each see one at random, for their session and the day. */
export function TaglineManager({ taglines, getAccessToken, onChanged, onClose }: Props) {
  const [drafts, setDrafts] = useState<Record<number, string>>({});
  const [newText, setNewText] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => e.key === 'Escape' && !busy && onClose();
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [busy, onClose]);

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

  const draftFor = (t: Tagline) => drafts[t.id] ?? t.text;
  const clearDraft = (id: number) =>
    setDrafts((current) => {
      const next = { ...current };
      delete next[id];
      return next;
    });

  async function save(t: Tagline) {
    const text = tidy(draftFor(t));
    if (!text) {
      setError('A tagline needs some text. Use Delete to remove it.');
      return;
    }
    if (await run((token) => taglinesApi.update(t.id, text, token))) clearDraft(t.id);
  }

  async function remove(t: Tagline) {
    const last = taglines.length === 1 ? ' It’s the last one, so the banner will show the original tagline.' : '';
    if (!window.confirm(`Delete “${t.text}”?${last}`)) return;
    if (await run((token) => taglinesApi.remove(t.id, token))) clearDraft(t.id);
  }

  async function add(e: FormEvent) {
    e.preventDefault();
    const text = tidy(newText);
    if (!text) return;
    if (await run((token) => taglinesApi.create(text, token))) setNewText('');
  }

  return (
    <div className="category-manager tagline-manager event-form">
      <h2>Taglines</h2>
      <p className="manager-hint">
        The line in the lime banner under the title. Each visitor sees one of these at random; it stays the same while
        they browse, and a new one is picked on their next visit or the next day. Shown in capitals.
      </p>

      <ol className="category-list">
        {taglines.map((t) => {
          const draft = draftFor(t);
          const dirty = tidy(draft) !== t.text;
          return (
            <li key={t.id} className="category-row tagline-row">
              <input
                className="row-name"
                value={draft}
                onChange={(e) => setDrafts((d) => ({ ...d, [t.id]: e.target.value }))}
                onKeyDown={(e) => e.key === 'Enter' && dirty && void save(t)}
                maxLength={MAX}
                aria-label="Tagline"
              />
              {dirty ? (
                <>
                  <button type="button" className="row-button" onClick={() => void save(t)} disabled={busy}>
                    Save
                  </button>
                  <button type="button" className="row-button quiet" onClick={() => clearDraft(t.id)} disabled={busy}>
                    Undo
                  </button>
                </>
              ) : (
                <button type="button" className="row-button danger" onClick={() => void remove(t)} disabled={busy}>
                  Delete
                </button>
              )}
            </li>
          );
        })}
      </ol>

      <form className="category-row tagline-row add-row" onSubmit={add}>
        <input
          className="row-name"
          value={newText}
          onChange={(e) => setNewText(e.target.value)}
          placeholder="New tagline"
          maxLength={MAX}
          aria-label="New tagline"
        />
        <button type="submit" className="row-button" disabled={busy || !tidy(newText)}>
          Add
        </button>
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
