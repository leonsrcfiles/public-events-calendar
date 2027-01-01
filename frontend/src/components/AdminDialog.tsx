import { useRef, type ReactNode } from 'react';
import { CloseGuardContext, type CloseGuard } from './closeGuard';
import { Dialog } from './Dialog';

type Props = {
  /** What screen readers call the window. */
  label: string;
  onClose: () => void;
  children: ReactNode;
};

/**
 * The window around an admin screen. Clicking beside it, its × (which stays in view while scrolling) and Escape all
 * close it, asking first when something isn't saved (see useCloseGuard).
 */
export function AdminDialog({ label, onClose, children }: Props) {
  const guard = useRef<CloseGuard>({ busy: false, unsaved: false });

  function close() {
    if (guard.current.busy) return;
    if (guard.current.unsaved && !window.confirm('Close without saving your changes?')) return;
    onClose();
  }

  return (
    <Dialog backdropClass="modal-backdrop" className="event-modal wide admin-dialog" label={label} onClose={close}>
      <div className="admin-dialog-close">
        <button type="button" className="modal-close" onClick={close} aria-label={`Close ${label}`}>
          ×
        </button>
      </div>
      <CloseGuardContext value={guard}>{children}</CloseGuardContext>
    </Dialog>
  );
}
