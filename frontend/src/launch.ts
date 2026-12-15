// "Coming soon" mode: until launch, visitors see the ComingSoon page instead of the calendar.
//
// Turned on by VITE_COMING_SOON=true, which frontend/.env.production sets for the deployed site.
// `npm run dev` doesn't read that file, so the real site still shows locally.
// To launch: set VITE_COMING_SOON=false in frontend/.env.production (or delete that line) and push.
//
// To see the real site while it's in coming-soon mode, open https://leonsqueercalendar.com/?preview
// (remembered in this browser; ?preview=off to go back). Signing in as admin works from there.
// This only hides the page; the calendar data itself is still publicly readable.

const PREVIEW_KEY = 'lqc-preview';

export function showComingSoon(): boolean {
  if (import.meta.env.VITE_COMING_SOON !== 'true') return false;

  const params = new URLSearchParams(window.location.search);
  try {
    if (params.get('preview') === 'off') localStorage.removeItem(PREVIEW_KEY);
    else if (params.has('preview')) localStorage.setItem(PREVIEW_KEY, '1');
    return localStorage.getItem(PREVIEW_KEY) !== '1';
  } catch {
    return !params.has('preview');
  }
}
