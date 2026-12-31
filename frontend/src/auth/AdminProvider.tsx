import { useMemo, type ReactNode } from 'react';
import { InteractionRequiredAuthError } from '@azure/msal-browser';
import { MsalProvider, useMsal } from '@azure/msal-react';
import { ADMIN_ROLE, apiScope, msalInstance } from './authConfig';
import { AdminContext, disabledAdminState, type AdminState } from './adminContext';
import { setLiveReads } from '../api/http';

export function AdminProvider({ children }: { children: ReactNode }) {
  if (!msalInstance) {
    return <AdminContext.Provider value={disabledAdminState}>{children}</AdminContext.Provider>;
  }

  return (
    <MsalProvider instance={msalInstance}>
      <MsalAdminBridge>{children}</MsalAdminBridge>
    </MsalProvider>
  );
}

function MsalAdminBridge({ children }: { children: ReactNode }) {
  const { instance, accounts } = useMsal();
  const account = instance.getActiveAccount() ?? accounts[0] ?? null;
  const roles = (account?.idTokenClaims?.roles as string[] | undefined) ?? [];
  const isAdmin = roles.includes(ADMIN_ROLE);
  // Set during render, before the calendar's first load runs: admins read straight from the API.
  // Silent only: loading the calendar must never open a sign-in popup.
  setLiveReads(
    isAdmin && account
      ? async () => (await instance.acquireTokenSilent({ scopes: [apiScope], account })).accessToken
      : null,
  );

  const value = useMemo<AdminState>(() => {
    return {
      enabled: true,
      account,
      isAdmin,
      signIn: async () => {
        const result = await instance.loginPopup({ scopes: [apiScope] });
        instance.setActiveAccount(result.account);
      },
      signOut: async () => {
        await instance.logoutRedirect({ account });
      },
      getAccessToken: async () => {
        if (!account) throw new Error('Not signed in.');
        try {
          const result = await instance.acquireTokenSilent({ scopes: [apiScope], account });
          return result.accessToken;
        } catch (error) {
          if (error instanceof InteractionRequiredAuthError) {
            const result = await instance.acquireTokenPopup({ scopes: [apiScope], account });
            return result.accessToken;
          }
          throw error;
        }
      },
    };
  }, [instance, account, isAdmin]);

  return <AdminContext.Provider value={value}>{children}</AdminContext.Provider>;
}
