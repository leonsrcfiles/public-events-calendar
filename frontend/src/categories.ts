// Categories now live in the database and are edited in the admin portal (Categories button).
// The starting list and colors are in backend/Events.Api/Data/CategorySetup.cs.

/** Same rule as the API: trimmed, single spaces, uppercase. */
export const normalizeCategory = (name: string) => name.trim().split(/\s+/).filter(Boolean).join(' ').toUpperCase();
