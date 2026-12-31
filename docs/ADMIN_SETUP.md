# Admin sign-in setup (Microsoft Entra ID)

The calendar is public to read. Adding, editing and deleting events requires signing in
with a Microsoft account that has the **Events.Admin** role. The API checks this on every
request, so hiding buttons in the UI is not what protects the data.

You need to do this once. It uses a single app registration for both the website and the API.

## 1. Create the app registration

1. Go to https://portal.azure.com → **Microsoft Entra ID** → **App registrations** → **New registration**.
2. Name: `Queer Calendar` (anything you like).
3. Supported account types: **Accounts in this organizational directory only (single tenant)**.
4. Redirect URI: platform **Single-page application (SPA)**, URI `http://localhost:5173/redirect.html`.
5. Click **Register**. On the Overview page, copy:
   - **Application (client) ID**
   - **Directory (tenant) ID**

## 2. Expose the API scope

1. In the app registration → **Expose an API** → next to *Application ID URI* click **Add** and accept
   the default `api://<client-id>`. Save.
2. **Add a scope**:
   - Scope name: `Events.Manage`
   - Who can consent: **Admins only**
   - Admin consent display name: `Manage calendar events`
   - Admin consent description: `Create, edit and delete calendar events`
   - State: Enabled → **Add scope**.

## 3. Create the admin role

1. **App roles** → **Create app role**:
   - Display name: `Event Admin`
   - Allowed member types: **Users/Groups**
   - Value: `Events.Admin` (must match exactly)
   - Description: `Can manage calendar events`
   - Enabled → **Apply**.

## 4. Let the website call the API

Nothing needs to be deployed for this. The "API" here is the `Events.Manage` scope you defined in
step 2 on this same app registration (it is both the website and the API). Azure only issues
tokens; your backend checks them, whether it runs on localhost or in Azure.

1. **API permissions** → **Add a permission** → **My APIs** tab → `Queer Calendar`.
   (Not listed? Try the **APIs my organization uses** tab and search for the name or client ID.
   Still missing? Go back to **Expose an API** and check the Application ID URI is set and
   `Events.Manage` is listed as Enabled.)
2. **Delegated permissions** → tick `Events.Manage` → **Add permissions**.
3. Click **Grant admin consent for <your directory>** → Yes.

## 5. Restrict sign-in and make yourself admin

1. Go to **Microsoft Entra ID** → **Enterprise applications** → `Queer Calendar`.
2. **Properties** → **Assignment required?** = **Yes** → Save. (Only people you assign can sign in at all.)
3. **Users and groups** → **Add user/group** → pick yourself → role **Event Admin** → **Assign**.

## 6. Configure the backend

In `backend/Events.Api/appsettings.json`, fill in (these IDs are not secrets):

```json
"AzureAd": {
  "Instance": "https://login.microsoftonline.com/",
  "TenantId": "<directory-tenant-id>",
  "ClientId": "<application-client-id>"
}
```

## 7. Configure the frontend

Copy `frontend/.env.example` to `frontend/.env.local` and fill in:

```
VITE_AZURE_CLIENT_ID=<application-client-id>
VITE_AZURE_TENANT_ID=<directory-tenant-id>
VITE_API_SCOPE=api://<application-client-id>/Events.Manage
VITE_API_BASE_URL=
```

Restart `npm run dev` after changing `.env.local`.

## 8. Try it

Run the backend and frontend as usual, open http://localhost:5173/#/admin, click **Admin sign in**.
(On the live site: https://leonsqueercalendar.com/#/admin. The button shows only at that address.)
After signing in you'll see **+ Add event**; click a date to add an event there, or click an
event to edit or delete it. Signed-out visitors only see the calendar.

---

## Before going live on Azure (later)

- **Redirect URI**: add `https://<your-site>/redirect.html` to the SPA redirect URIs (step 1).
- **CORS**: if the API is on a different host than the site, set `Cors:AllowedOrigins` to the
  site's URL (App Service setting `Cors__AllowedOrigins__0`) and `VITE_API_BASE_URL` to the API URL.
- **Real client IPs for rate limiting**: on App Service set `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true`.
- **Database**: SQLite is for local development. Switch to Azure SQL by adding the
  `Microsoft.EntityFrameworkCore.SqlServer` package, changing `UseSqlite` to `UseSqlServer` in
  `Program.cs`, and setting the `ConnectionStrings__Events` app setting. At that point, switch from
  `EnsureCreated()` to EF Core migrations so future schema changes don't lose data.
- The API refuses to start outside Development if `AzureAd` isn't configured, and sample events are
  only seeded in Development.

## What protects the admin actions

- The API only accepts Entra ID access tokens issued by your tenant for this app (issuer, audience,
  signature and expiry are validated).
- Create/update/delete require both the `Events.Admin` role and the `Events.Manage` scope.
- Any new API endpoint is admin-only by default unless marked `[AllowAnonymous]`.
- Only you (or people you assign) can sign in, because assignment is required.
- Input is validated (lengths, hex colors, end after start), and clients can't set ids or timestamps.
- Per-IP rate limiting (120 requests/minute), CORS limited to your site, security headers, HSTS
  and no error details in production.
- Tokens are kept in session storage and cleared when the tab closes.
