import { PublicClientApplication, type Configuration } from '@azure/msal-browser';

// These values are public identifiers, not secrets. Set them in frontend/.env.local
const clientId = import.meta.env.VITE_AZURE_CLIENT_ID as string | undefined;
const tenantId = import.meta.env.VITE_AZURE_TENANT_ID as string | undefined;

export const apiScope =
  (import.meta.env.VITE_API_SCOPE as string | undefined) ??
  (clientId ? `api://${clientId}/Events.Manage` : '');

export const ADMIN_ROLE = 'Events.Admin';

export const authEnabled = Boolean(clientId && tenantId);

const msalConfig: Configuration = {
  auth: {
    clientId: clientId ?? '',
    authority: `https://login.microsoftonline.com/${tenantId}`,
    // Popup and silent sign-in responses land on this small bridge page.
    redirectUri: `${window.location.origin}/redirect.html`,
    postLogoutRedirectUri: window.location.origin,
  },
  cache: {
    // Tokens are cleared when the tab closes.
    cacheLocation: 'sessionStorage',
  },
};

export const msalInstance = authEnabled ? new PublicClientApplication(msalConfig) : null;
