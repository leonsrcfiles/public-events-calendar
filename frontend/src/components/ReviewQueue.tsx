import { useCallback, useEffect, useRef, useState } from 'react';
import { botApi, suggestionsApi, type BotStatus, type PasteResult, type Suggestion } from '../api/bot';
import type { Category } from '../api/categories';
import { imageSrc } from '../api/events';
import type { Location } from '../api/locations';
import { categoryBackground, normalizeCategory, readableTextColor } from '../categories';
import { describeRecurrence } from '../recurrence';
import { PastePost } from './PastePost';

type Props = {
  categories: Category[];
  locations: Location[];
  getAccessToken: () => Promise<string>;
  /** Open the event form, filled in from this suggestion. */
  onReview: (suggestion: Suggestion) => void;
  /** Tell the top bar how many are waiting. */
  onPendingChange: (count: number) => void;
  onClose: () => void;
};

const plural = (n: number, word: string) => `${n} ${word}${n === 1 ? '' : 's'}`;

function formatWhen(s: Suggestion) {
  const start = new Date(s.start);
  const date = start.toLocaleDateString('en-US', { weekday: 'short', month: 'short', day: 'numeric' });
  const time = (d: Date) => d.toLocaleTimeString('en-US', { hour: 'numeric', minute: '2-digit' });
  return s.end ? `${date}, ${time(start)} – ${time(new Date(s.end))}` : `${date}, ${time(start)}`;
}

const formatStamp = (utc: string) =>
  new Date(utc).toLocaleString('en-US', { month: 'short', day: 'numeric', hour: 'numeric', minute: '2-digit' });

const hourLabel = (hour: number) => new Date(2000, 0, 1, hour).toLocaleTimeString('en-US', { hour: 'numeric' });

export function ReviewQueue({ categories, locations, getAccessToken, onReview, onPendingChange, onClose }: Props) {
  const [items, setItems] = useState<Suggestion[] | null>(null);
  const [status, setStatus] = useState<BotStatus | null>(null);
  const [scope, setScope] = useState('');
  const [includeDismissed, setIncludeDismissed] = useState(false);
  // "Dismiss all" asks once more before it acts.
  const [confirmingDismissAll, setConfirmingDismissAll] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  // Keep the latest token getter without re-running the effects below.
  const tokenRef = useRef(getAccessToken);
  useEffect(() => {
    tokenRef.current = getAccessToken;
  });

  const refresh = useCallback(async () => {
    try {
      const token = await tokenRef.current();
      const [list, nextStatus] = await Promise.all([suggestionsApi.list(token), botApi.status(token)]);
      setItems(list);
      setStatus(nextStatus);
    } catch (err) {
      setError(err instanceof Error ? err.message : "Couldn't load the review list.");
    }
  }, []);

  useEffect(() => {
    void refresh();
  }, [refresh]);

  // While the bot is checking, refresh every few seconds so new finds appear.
  useEffect(() => {
    if (!status?.running) return;
    const timer = window.setInterval(() => void refresh(), 3000);
    return () => window.clearInterval(timer);
  }, [status?.running, refresh]);

  useEffect(() => {
    if (items) onPendingChange(items.length);
  }, [items, onPendingChange]);

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => e.key === 'Escape' && !busy && onClose();
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [busy, onClose]);

  async function checkNow() {
    setBusy(true);
    setError(null);
    try {
      await botApi.run(scope ? Number(scope) : null, await getAccessToken(), includeDismissed);
      setIncludeDismissed(false); // a one-off: the next check skips dismissed events again
      await refresh();
    } catch (err) {
      setError(err instanceof Error ? err.message : "Couldn't start the check.");
    } finally {
      setBusy(false);
    }
  }

  // After a paste: show the new finds; if there's exactly one, go straight to its form.
  async function handleRead(result: PasteResult) {
    if (result.added.length === 1) {
      onReview(result.added[0]);
      return;
    }
    await refresh();
  }

  async function dismiss(s: Suggestion) {
    setBusy(true);
    setError(null);
    try {
      await suggestionsApi.dismiss(s.id, await getAccessToken());
      setItems((current) => current?.filter((x) => x.id !== s.id) ?? null);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Dismiss failed.');
    } finally {
      setBusy(false);
    }
  }

  async function dismissAll() {
    if (!items || items.length === 0) return;
    const ids = items.map((s) => s.id);
    setBusy(true);
    setError(null);
    try {
      await suggestionsApi.dismissMany(ids, await getAccessToken());
      setItems((current) => current?.filter((x) => !ids.includes(x.id)) ?? null);
      setConfirmingDismissAll(false);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Dismiss all failed.');
    } finally {
      setBusy(false);
    }
  }

  const checkable = locations.filter((l) => l.eventsUrl);
  const run = status?.lastRun;
  let statusText = 'The bot hasn’t checked yet.';
  if (status?.running && run) {
    statusText = `Checking ${run.scope.toLowerCase() === 'all locations' ? 'all events pages' : run.scope}… ${plural(run.postsRead, 'page')} read, ${plural(run.eventsFound, 'event')} found so far.`;
  } else if (run?.finishedUtc) {
    statusText = `Last checked ${formatStamp(run.finishedUtc)}: ${plural(run.postsRead, 'changed page')} read, ${plural(run.eventsFound, 'event')} found${run.errors ? `, ${plural(run.errors, 'problem')}` : ''}.`;
  }
  const schedule = status?.dailyEnabled ? `Checks every day at ${hourLabel(status.dailyRunHour)}.` : 'Daily checks are off.';

  return (
    <div className="category-manager review-queue event-form">
      <h2>To review</h2>
      <p className="manager-hint">
        Events found on your locations’ events pages or in posts you paste. Nothing goes on the calendar until you
        add it.
      </p>

      {status?.claudeReady && (
        <PastePost locations={locations} getAccessToken={getAccessToken} onRead={(r) => void handleRead(r)} />
      )}

      <h3>Events pages</h3>
      <div className="bot-bar">
        <span className="bot-status">
          {statusText} {schedule}
        </span>
        <select value={scope} onChange={(e) => setScope(e.target.value)} aria-label="Which locations to check">
          <option value="">All events pages</option>
          {checkable.map((l) => (
            <option key={l.id} value={l.id}>
              {l.name}
            </option>
          ))}
        </select>
        <label
          className="bot-include-dismissed"
          title="Suggest again events you dismissed before (just for this check)"
        >
          <input
            type="checkbox"
            checked={includeDismissed}
            onChange={(e) => setIncludeDismissed(e.target.checked)}
          />{' '}
          Include All
        </label>
        <button
          type="button"
          className="row-button"
          onClick={() => void checkNow()}
          disabled={busy || !status || status.running}
        >
          {status?.running ? 'Checking…' : 'Check now'}
        </button>
      </div>

      {run?.log && (
        <details className="bot-log">
          <summary>Details of the {status?.running ? 'current' : 'last'} check</summary>
          <pre>{run.log}</pre>
        </details>
      )}

      {items === null && !error && <p className="empty-state">Loading…</p>}
      <div className="found-heading">
        <h3>Found events{items && items.length > 0 ? ` (${items.length})` : ''}</h3>
        {items && items.length > 1 && !confirmingDismissAll && (
          <button
            type="button"
            className="row-button quiet"
            onClick={() => setConfirmingDismissAll(true)}
            disabled={busy}
          >
            Dismiss all
          </button>
        )}
      </div>
      {items && items.length > 1 && confirmingDismissAll && (
        <div className="dismiss-all-confirm" role="alert">
          <span>
            Dismiss all {items.length} found events? The bot won’t suggest them again unless you tick “Include All”
            when checking.
          </span>
          <button type="button" className="row-button danger" onClick={() => void dismissAll()} disabled={busy}>
            {busy ? 'Dismissing…' : `Dismiss ${items.length}`}
          </button>
          <button type="button" className="row-button quiet" onClick={() => setConfirmingDismissAll(false)} disabled={busy}>
            Cancel
          </button>
        </div>
      )}
      {items?.length === 0 && <p className="empty-state">Nothing to review right now.</p>}

      {items && items.length > 0 && (
        <ul className="suggestion-list">
          {items.map((s) => {
            const category = categories.find((c) => c.name === normalizeCategory(s.category));
            return (
              <li key={s.id} className="suggestion">
                {s.image ? (
                  <img className="suggestion-image" src={imageSrc(s.image)} alt="" />
                ) : (
                  <span className="suggestion-image empty" aria-hidden="true">
                    ✦
                  </span>
                )}
                <div className="suggestion-body">
                  <strong className="suggestion-title">{s.title}</strong>
                  <span>{formatWhen(s)}</span>
                  {s.recurrence && (
                    <span className="suggestion-repeat">↻ {describeRecurrence(s.recurrence, s.start)}</span>
                  )}
                  <span className="suggestion-meta">
                    {s.location}
                    {category && (
                      <span
                        className="suggestion-category"
                        style={{ background: categoryBackground(category), color: readableTextColor(category) }}
                      >
                        {category.name}
                      </span>
                    )}
                  </span>
                  {s.description && <span className="suggestion-description">{s.description}</span>}
                  {(s.notes || s.confidence === 'low') && (
                    <span className={`suggestion-notes ${s.confidence === 'low' ? 'is-low' : ''}`}>
                      {s.confidence === 'low' ? 'Unsure. ' : ''}
                      {s.notes}
                    </span>
                  )}
                  {s.sourceUrl ? (
                    <a className="location-link-out" href={s.sourceUrl} target="_blank" rel="noopener noreferrer">
                      View the event ↗
                    </a>
                  ) : (
                    <span className="suggestion-source">From a pasted post</span>
                  )}
                </div>
                <div className="suggestion-actions">
                  <button type="button" className="row-button" onClick={() => onReview(s)} disabled={busy}>
                    Review &amp; add
                  </button>
                  <button type="button" className="row-button quiet" onClick={() => void dismiss(s)} disabled={busy}>
                    Dismiss
                  </button>
                </div>
              </li>
            );
          })}
        </ul>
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
