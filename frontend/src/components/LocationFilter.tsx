import { useState, useSyncExternalStore } from 'react';

/** A neighborhood with its places, or (name '') the places without one. */
export type PlaceGroup = { name: string; places: string[] };

type Props = {
  /** Neighborhoods by name, the places without one last. */
  groups: PlaceGroup[];
  /** The picked places; none = all of them. */
  picked: string[];
  onPick: (places: string[]) => void;
};

/** What's picked, in few words: a whole neighborhood by its name, else each place. */
// eslint-disable-next-line react-refresh/only-export-components
export function pickedNames(groups: PlaceGroup[], picked: string[]): string[] {
  return groups.flatMap((g) =>
    g.name && g.places.length > 1 && g.places.every((p) => picked.includes(p)) ? [g.name] : g.places.filter((p) => picked.includes(p)),
  );
}

// Where the filters sit above the calendar, behind "Show filters" (same width as in App.css).
const FILTERS_ABOVE = '(max-width: 1200px)';
const filtersAboveNow = () => window.matchMedia(FILTERS_ABOVE).matches;
const watchFiltersAbove = (onChange: () => void) => {
  const query = window.matchMedia(FILTERS_ABOVE);
  query.addEventListener('change', onChange);
  return () => query.removeEventListener('change', onChange);
};

/**
 * Visitors' location filter: whole neighborhoods, or single places inside them. On computers it's a column of its own
 * beside the categories, always showing. On phones and tablets it starts open and its heading folds it away.
 */
export function LocationFilter({ groups, picked, onPick }: Props) {
  const canFold = useSyncExternalStore(watchFiltersAbove, filtersAboveNow);
  const [unfolded, setUnfolded] = useState(true);
  const open = !canFold || unfolded;
  // Neighborhoods whose places are showing.
  const [expanded, setExpanded] = useState<string[]>([]);
  const names = pickedNames(groups, picked);
  const heading = `Location${names.length > 0 ? ` (${names.length})` : ''}`;
  const hasNeighborhoods = groups.some((g) => g.name);

  const toggle = (places: string[]) =>
    onPick(places.every((p) => picked.includes(p)) ? picked.filter((p) => !places.includes(p)) : [...new Set([...picked, ...places])]);

  const placeButton = (place: string) => (
    <button
      key={place}
      type="button"
      className={`place-button ${picked.includes(place) ? 'active' : ''}`}
      aria-pressed={picked.includes(place)}
      onClick={() => toggle([place])}
    >
      {place}
    </button>
  );

  return (
    <div className="location-filter">
      {canFold ? (
        <button type="button" className="location-filter-label" aria-expanded={open} onClick={() => setUnfolded(!unfolded)}>
          <span>{heading}</span>
          <span aria-hidden="true">{open ? '▴' : '▾'}</span>
        </button>
      ) : (
        <span className="location-filter-label">{heading}</span>
      )}

      {!open && names.length > 0 && <span className="location-filter-picked">{names.join(' · ')}</span>}

      {open && (
        <div className="place-list">
          <button
            type="button"
            className={`place-button place-all ${picked.length === 0 ? 'active' : ''}`}
            aria-pressed={picked.length === 0}
            onClick={() => onPick([])}
          >
            All locations
          </button>

          {!hasNeighborhoods && groups.flatMap((g) => g.places.map(placeButton))}

          {hasNeighborhoods &&
            groups.map((g) => {
              const label = g.name || 'Other places';
              const count = g.places.filter((p) => picked.includes(p)).length;
              const whole = count === g.places.length;
              const showing = expanded.includes(g.name);
              return (
                <div key={g.name} className={`place-group ${showing ? 'is-open' : ''}`}>
                  <div className="place-group-row">
                    <button
                      type="button"
                      className={`place-button ${whole ? 'active' : count > 0 ? 'partly' : ''}`}
                      aria-pressed={whole ? true : count > 0 ? 'mixed' : false}
                      title={whole ? `Unpick all of ${label}` : `Pick all of ${label}`}
                      onClick={() => toggle(g.places)}
                    >
                      {label}
                    </button>
                    <button
                      type="button"
                      className="place-expand"
                      aria-expanded={showing}
                      aria-label={`${showing ? 'Hide' : 'Show'} the places in ${label}`}
                      onClick={() => setExpanded(showing ? expanded.filter((n) => n !== g.name) : [...expanded, g.name])}
                    >
                      {showing ? '▴' : '▾'}
                    </button>
                  </div>
                  {showing && <div className="place-group-places">{g.places.map(placeButton)}</div>}
                </div>
              );
            })}
        </div>
      )}
    </div>
  );
}
