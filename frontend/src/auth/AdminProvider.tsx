import { useMemo, type ReactNode } from 'react';
import { InteractionRequiredAuthError } from '@azure/msal-browser';
import { MsalProvider, useMsal } from '@azure/msal-react';
import { ADMIN_ROLE, apiScope, msalInstance } from './authConfig';
import { AdminContext, disabledAdminState, type AdminState } from './adminContext';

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

  const value = useMemo<AdminState>(() => {
    const roles = (account?.idTokenClaims?.roles as string[] | undefined) ?? [];

    return {
      enabled: true,
      account,
      isAdmin: roles.includes(ADMIN_ROLE),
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
  }, [instance, account]);

  return <AdminContext.Provider value={value}>{children}</AdminContext.Provider>;
}
