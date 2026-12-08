import { broadcastResponseToMainFrame } from '@azure/msal-browser/redirect-bridge';

// Hands the sign-in response from the popup back to the main window.
broadcastResponseToMainFrame().catch((error: unknown) => {
  console.error('Sign-in redirect failed', error);
});
