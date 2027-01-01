import { useEffect, useRef, type KeyboardEvent, type ReactNode } from 'react';

type Props = {
  /** Classes of the dark layer behind the window, and of the window itself. */
  backdropClass: string;
  className?: string;
  /** What screen readers call the window: a text, or the id of its heading. */
  label?: string;
  labelledBy?: string;
  /** Pressing Escape or clicking outside. */
  onClose: () => void;
  /** A click anywhere closes it, on what it shows too (a full-screen picture). */
  closeOnClick?: boolean;
  children: ReactNode;
};

// Open windows, the last one on top: Escape closes only that one.
const open: symbol[] = [];

const FOCUSABLE = 'a[href], button:not([disabled]), input:not([disabled]), select:not([disabled]), textarea:not([disabled])';

/**
 * A window over the page that works without a mouse or a screen: the keyboard moves into it when it opens, stays in it
 * while it's open, and goes back to where it was when it closes; screen readers announce its name.
 */
export function Dialog({ backdropClass, className, label, labelledBy, onClose, closeOnClick = false, children }: Props) {
  const ref = useRef<HTMLDivElement>(null);
  const close = useRef(onClose);
  // The press started outside too: selecting text in a box and letting go outside the window doesn't close it.
  const pressedOutside = useRef(false);
  useEffect(() => {
    close.current = onClose;
  }, [onClose]);

  useEffect(() => {
    const id = Symbol();
    const before = document.activeElement as HTMLElement | null;
    open.push(id);
    ref.current?.focus({ preventScroll: true });

    const onKey = (e: globalThis.KeyboardEvent) => {
      if (e.key !== 'Escape' || open[open.length - 1] !== id) return;
      // Only this window: the calendar's own pop-up of a day's events (if this was opened from it) stays up.
      e.stopPropagation();
      close.current();
    };
    // (Capturing on window: before the calendar's own listener on document.)
    window.addEventListener('keydown', onKey, true);
    return () => {
      window.removeEventListener('keydown', onKey, true);
      open.splice(open.indexOf(id), 1);
      if (before?.isConnected) before.focus({ preventScroll: true });
    };
  }, []);

  // Tab goes round inside the window.
  function handleTab(e: KeyboardEvent<HTMLDivElement>) {
    if (e.key !== 'Tab') return;
    const items = [...e.currentTarget.querySelectorAll<HTMLElement>(FOCUSABLE)].filter((el) => el.offsetParent !== null);
    const first = items[0];
    const last = items[items.length - 1];
    const now = document.activeElement;
    if (!first) {
      e.preventDefault();
    } else if (e.shiftKey && (now === first || now === e.currentTarget)) {
      e.preventDefault();
      last.focus();
    } else if (!e.shiftKey && now === last) {
      e.preventDefault();
      first.focus();
    }
  }

  return (
    <div
      className={backdropClass}
      onMouseDown={(e) => {
        pressedOutside.current = e.target === e.currentTarget;
        // The calendar closes its pop-up of a day's events on any press outside it: presses in this window don't count.
        e.stopPropagation();
      }}
      onClick={(e) => {
        if (closeOnClick || (pressedOutside.current && e.target === e.currentTarget)) onClose();
      }}
    >
      <div
        ref={ref}
        className={className}
        role="dialog"
        aria-modal="true"
        aria-label={label}
        aria-labelledby={labelledBy}
        tabIndex={-1}
        onKeyDown={handleTab}
        onClick={closeOnClick ? undefined : (e) => e.stopPropagation()}
      >
        {children}
      </div>
    </div>
  );
}
