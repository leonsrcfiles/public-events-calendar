import { useCallback, useEffect, useRef, useState } from 'react';
import { botApi, suggestionsApi, type BotStatus, type Suggestion } from '../api/bot';
import type { Category } from '../api/categories';
import { imageSrc, type CalendarEvent } from '../api/events';
import type { Location } from '../api/locations';
import { sourcesApi, type Source } from '../api/sources';
import { categoryBackground, normalizeCategory, readableTextColor } from '../categories';
import { describeRecurrence } from '../recurrence';

type Props = {
  categories: Category[];
  locations: Location[];
  getAccessToken: () => Promise<string>;
  /** Open the event form, filled in from this suggestion. */
  onReview: (suggestion: Suggestion) => void;
  /** Tell the top bar how many are waiting. */
  onPendingChange: (count: number) => void;
  /** "Add all" put these on the calendar. */
  onAdded: (events: CalendarEvent[]) => void;
  onClose: () => void;
};

const plural = (n: number, word: string) => `${n} ${word}${n === 1 ? '' : 's'}`;

function formatWhen(s: Suggestion) {
  const start = new Date(s.start);
  const date = start.toLocaleDateString('en-US', { weekday: 'short', month: 'short', day: 'numeric' });
  if (s.timeUnknown) return `${date}, time not stated`;
  const time = (d: Date) => d.toLocaleTimeString('en-US', { hour: 'numeric', minute: '2-digit' });
  return s.end ? `${date}, ${time(start)} – ${time(new Date(s.end))}` : `${date}, ${time(start)}`;
}

const formatStamp = (utc: string) =>
  new Date(utc).toLocaleString('en-US', { month: 'short', day: 'numeric', hour: 'numeric', minute: '2-digit' });

const hourLabel = (hour: number) => new Date(2000, 0, 1, hour).toLocaleTimeString('en-US', { hour: 'numeric' });

export function ReviewQueue({ categories, locations, getAccessToken, onReview, onPendingChange, onAdded, onClose }: Props) {
  const [items, setItems] = useState<Suggestion[] | null>(null);
  const [status, setStatus] = useState<BotStatus | null>(null);
  // What to check: '' for everything, a location's id, or "source:<id>".
  const [scope, setScope] = useState('');
  const [sources, setSources] = useState<Source[]>([]);
  const [includeDismissed, setIncludeDismissed] = useState(false);
  // "Dismiss all" asks once more before it acts.
  const [confirmingDismissAll, setConfirmingDismissAll] = useState(false);
  // The source whose finds "Add all" is about to add (it asks once more too).
  const [confirmingAdd, setConfirmingAdd] = useState<string | null>(null);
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

  // The sources to pick from. Without them (an older backend) the list just shows locations.
  useEffect(() => {
    let cancelled = false;
    tokenRef
      .current()
      .then((token) => sourcesApi.list(token))
      .then((list) => !cancelled && setSources(list))
      .catch(() => {});
    return () => {
      cancelled = true;
    };
  }, []);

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
      const target = scope.startsWith('source:')
        ? { sourceId: Number(scope.slice(7)) }
        : scope
          ? { locationId: Number(scope) }
          : {};
      await botApi.run(target, await getAccessToken(), includeDismissed);
      setIncludeDismissed(false); // a one-off: the next check skips dismissed events again
      await refresh();
    } catch (err) {
      setError(err instanceof Error ? err.message : "Couldn't start the check.");
    } finally {
      setBusy(false);
    }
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

  async function addAll(source: string) {
    const ids = items?.filter((s) => s.source === source).map((s) => s.id) ?? [];
    if (ids.length === 0) return;
    setBusy(true);
    setError(null);
    try {
      const { events } = await suggestionsApi.approveMany(ids, await getAccessToken());
      onAdded(events);
      setConfirmingAdd(null);
      await refresh();
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Add all failed.');
    } finally {
      setBusy(false);
    }
  }

  // Sources with finds waiting, each with an "Add all" button. (A location's finds are reviewed one by one.)
  const waitingSources = [...new Set(items?.map((s) => s.source).filter((name): name is string => !!name))];
  const addingItems = items?.filter((s) => s.source === confirmingAdd) ?? [];
  const addingUntimed = addingItems.filter((s) => s.timeUnknown).length;

  const checkable = locations.filter((l) => l.eventsUrl || l.instagram);
  const run = status?.lastRun;
  let statusText = 'The bot hasn’t checked yet.';
  if (status?.running && run) {
    statusText = `Checking ${run.scope.toLowerCase() === 'all locations' ? 'everything' : run.scope}… ${plural(run.postsRead, 'page')} read, ${plural(run.eventsFound, 'event')} found so far.`;
  } else if (run?.finishedUtc) {
    statusText = `Last checked ${formatStamp(run.finishedUtc)}: ${plural(run.postsRead, 'page')} read, ${plural(run.eventsFound, 'event')} found${run.errors ? `, ${plural(run.errors, 'problem')}` : ''}.`;
  }
  const schedule = status?.dailyEnabled ? `Checks every day at ${hourLabel(status.dailyRunHour)}.` : 'Daily checks are off.';

  return (
    <div className="category-manager review-queue event-form">
      <h2>To review</h2>
      <p className="manager-hint">
        Events the bot found on your locations’ events pages and Instagram posts, and on your sources. Nothing goes on
        the calendar until you add it.
      </p>

      <h3>Events pages, Instagram and sources</h3>
      {status && !status.instagramReady && locations.some((l) => l.instagram) && (
        <p className="manager-hint">Instagram isn’t connected yet, so checks skip Instagram accounts.</p>
      )}
      <div className="bot-bar">
        <span className="bot-status">
          {statusText} {schedule}
        </span>
        <select value={scope} onChange={(e) => setScope(e.target.value)} aria-label="What to check">
          <option value="">Everything</option>
          <optgroup label="Locations">
            {checkable.map((l) => (
              <option key={l.id} value={l.id}>
                {l.name}
              </option>
            ))}
          </optgroup>
          {sources.length > 0 && (
            <optgroup label="Sources">
              {sources.map((s) => (
                <option key={s.id} value={`source:${s.id}`}>
                  {s.name}
                </option>
              ))}
            </optgroup>
          )}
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
      {waitingSources.length > 0 && confirmingAdd === null && (
        <div className="add-all-bar">
          {waitingSources.map((name) => (
            <button key={name} type="button" className="row-button" onClick={() => setConfirmingAdd(name)} disabled={busy || status?.running}>
              Add all {items?.filter((s) => s.source === name).length} from {name}
            </button>
          ))}
        </div>
      )}
      {confirmingAdd !== null && addingItems.length > 0 && (
        <div className="dismiss-all-confirm" role="alert">
          <span>
            Put {plural(addingItems.length, 'event')} from {confirmingAdd} on the calendar now, just as they’re listed
            here?
            {addingUntimed > 0 &&
              ` ${addingUntimed === addingItems.length ? 'None has' : `${addingUntimed} don’t have`} a start time, so visitors see “See flyer for time”.`}{' '}
            Dismiss any you don’t want first. You can edit or delete each one afterwards.
          </span>
          <button type="button" className="row-button" onClick={() => void addAll(confirmingAdd)} disabled={busy}>
            {busy ? 'Adding…' : `Add ${addingItems.length}`}
          </button>
          <button type="button" className="row-button quiet" onClick={() => setConfirmingAdd(null)} disabled={busy}>
            Cancel
          </button>
        </div>
      )}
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
                  {s.source && <span className="suggestion-source">Found on {s.source}</span>}
                  {s.description && <span className="suggestion-description">{s.description}</span>}
                  {(s.notes || s.confidence === 'low') && (
                    <span className={`suggestion-notes ${s.confidence === 'low' ? 'is-low' : ''}`}>
                      {s.confidence === 'low' ? 'Unsure. ' : ''}
                      {s.notes}
                    </span>
                  )}
                  {s.sourceUrl ? (
                    <a className="location-link-out" href={s.sourceUrl} target="_blank" rel="noopener noreferrer">
                      {/instagram\.com\//i.test(s.sourceUrl) ? 'View the post ↗' : 'View the event ↗'}
                    </a>
                  ) : (
                    <span className="suggestion-source">No link to the event</span>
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
