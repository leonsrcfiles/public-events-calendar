import { createContext, useContext } from 'react';
import type { AccountInfo } from '@azure/msal-browser';

export type AdminState = {
  /** Sign-in is configured (env vars are set). */
  enabled: boolean;
  account: AccountInfo | null;
  /** Signed in and has the Events.Admin role. The API enforces this too. */
  isAdmin: boolean;
  signIn: () => Promise<void>;
  signOut: () => Promise<void>;
  getAccessToken: () => Promise<string>;
};

export const disabledAdminState: AdminState = {
  enabled: false,
  account: null,
  isAdmin: false,
  signIn: async () => {},
  signOut: async () => {},
  getAccessToken: async () => {
    throw new Error('Sign-in is not configured.');
  },
};

export const AdminContext = createContext<AdminState>(disabledAdminState);

export function useAdmin() {
  return useContext(AdminContext);
}
