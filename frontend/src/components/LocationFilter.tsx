import { useState } from 'react';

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
const FILTERS_ABOVE = '(max-width: 1100px)';

/**
 * Visitors' location filter: whole neighborhoods, or single places inside them. Its heading folds it away. It starts open
 * on phones and tablets ("Show filters" already hides it there), folded in the narrow column beside the calendar.
 */
export function LocationFilter({ groups, picked, onPick }: Props) {
  const [open, setOpen] = useState(() => window.matchMedia(FILTERS_ABOVE).matches);
  // Neighborhoods whose places are showing.
  const [expanded, setExpanded] = useState<string[]>([]);
  const names = pickedNames(groups, picked);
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
      <button type="button" className="location-filter-label" aria-expanded={open} onClick={() => setOpen(!open)}>
        <span>Location{names.length > 0 && ` (${names.length})`}</span>
        <span aria-hidden="true">{open ? '▴' : '▾'}</span>
      </button>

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
