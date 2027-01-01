import { createContext, useContext, useEffect, type RefObject } from 'react';

export type CloseGuard = {
  /** Something is being saved: the screen can't be closed just now. */
  busy: boolean;
  /** Something was typed or picked that isn't saved yet: ask before closing. */
  unsaved: boolean;
};

/** Where the screen inside an AdminDialog keeps its CloseGuard. */
export const CloseGuardContext = createContext<RefObject<CloseGuard> | null>(null);

/** Called by an admin screen to tell the AdminDialog around it whether it can close. */
export function useCloseGuard(busy: boolean, unsaved: boolean) {
  const guardRef = useContext(CloseGuardContext);
  useEffect(() => {
    if (guardRef) guardRef.current = { busy, unsaved };
  }, [guardRef, busy, unsaved]);
}
