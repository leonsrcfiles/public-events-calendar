# Deploying to Azure

Everything Azure runs is described in `infrastructure/` (Bicep) and deployed by `.github/workflows/deploy.yml`
on every push to `main`. Target cost: **$0/month** (plus the domain), with a $5 budget alert as a safety net.

```
Visitors ─► Static Web App (Free)            the React site, on leonsqueercalendar.com
         └► Cloudflare R2 or Blob Storage      data/*.json (calendar snapshot) + images/*
Admins   ─► Container App "API" (scales to 0) ─► Azure SQL "events" (free offer, pauses when idle)
Daily    ─► Container Apps Job "bot" (same image, --run-bot), 15:00 UTC
```

**Why the snapshot:** the free database allowance is about 28 vCore-hours a month. If every visitor woke the API
and database, it would run out within days. So the API writes what the public calendar shows to Blob Storage
after every admin change, and visitors' browsers read that. The API and database only wake for admins, the
contact form and the daily bot. Signed-in admins read from the API directly, so they always see current data.

**Expect:** the first admin action after a quiet spell can take up to a minute while the database resumes.
Visitors never wait.

| Resource (prod) | What |
|---|---|
| `rg-lqc-prod` | resource group, made by `bootstrap.bicep` |
| `id-lqc-prod-deploy` | identity GitHub Actions signs in as (OIDC, no stored Azure secret) |
| `swa-lqc-prod` | Static Web App (Free) |
| `stlqcprod<random>` | storage account, public container `public` (read-only to the world; writes need Entra ID) |
| `sql-lqc-prod-<random>` / `events` | Azure SQL server (Entra ID sign-in only) and free database |
| `id-lqc-prod-api` | identity the API and bot use for SQL and Storage |
| `cae-lqc-prod`, `ca-lqc-prod-api`, `caj-lqc-prod-bot` | Container Apps environment, API, daily bot job |
| `log-lqc-prod` | logs (capped at 0.1 GB/day, inside the free 5 GB/month) |
| `budget-lqc-prod` | emails seattlequeercalendar@gmail.com at 80% of $5, and if $5 is forecast |

## First deployment (once)

You need: the [Azure CLI](https://learn.microsoft.com/cli/azure/install-azure-cli), the .NET 10 SDK, and
optionally the [GitHub CLI](https://cli.github.com/). Run everything from the repository root in PowerShell.

1. **Add the deploy workflow.** Save the `deploy.yml` file from this chat as `.github/workflows/deploy.yml`
   (it couldn't be written into your folder remotely).

   **Get your code onto `main`.** Finish the rebase that was in progress, commit, and don't push yet.
   Also stop tracking build output: `git rm -r --cached backend/Events.Api/bin backend/Events.Api/obj obj`,
   then add `bin/` and `obj/` to `.gitignore`.

2. **Fill in who you are** in `infrastructure/environments/prod.bicepparam` (`adminLogin`, `adminObjectId`):
   ```powershell
   az login
   az ad signed-in-user show --query "{login: userPrincipalName, id: id}"
   ```
   Use the same account that owns the admin sign-in app registration.

3. **Create the resource group and the deploy identity:**
   ```powershell
   ./infrastructure/scripts/bootstrap.ps1 -Environment prod
   ```
   It prints `AZURE_CLIENT_ID`, `AZURE_TENANT_ID` and `AZURE_SUBSCRIPTION_ID`. If you have the GitHub CLI it can
   create the `prod` GitHub environment and set them for you. Otherwise: GitHub repo › Settings › Environments ›
   New environment `prod` › add them as **variables**.

4. **Add secrets** to the `prod` environment (Settings › Environments › prod › Environment secrets):
   - `EMAIL_PASSWORD`: the Gmail app password for the contact form.
   - `INSTAGRAM_ACCESS_TOKEN`: optional, the Meta system user token the event bot reads Instagram posts with
     (see docs/EVENT_BOT_SETUP.md, "Instagram").

5. **Push to `main`.** The workflow builds the API image, deploys the infrastructure and uploads the site.
   GitHub publishes the image as a *private* package, which Azure can't pull, so the first deploy fails at the
   API. Fix it in one of two ways, then **Re-run failed jobs**:
   - Make the package public (simplest, no expiry): your GitHub profile › Packages ›
     `public-events-calendar-api` › Package settings › Change visibility › Public. The image holds the compiled
     API but no secrets; settings and keys are given to it by Azure at run time.
   - Or keep it private: create a classic personal access token with only `read:packages`, and add secrets
     `REGISTRY_USERNAME` (your GitHub username) and `REGISTRY_PASSWORD` (the token). Renew it before it expires.

6. **Connect the database and copy your local calendar into Azure.** Run the app locally once first, so
   `events.db` is up to date, then stop it:
   ```powershell
   ./infrastructure/scripts/first-setup.ps1 -Environment prod
   ```
   This adds the live site to the sign-in app's redirect addresses, gives the API's identity access to the
   database, and copies `backend/Events.Api/events.db` and `uploads/` to Azure. That replaces everything in the
   Azure database, so later runs need `-SkipImport`.

7. **Put the site on leonsqueercalendar.com:**
   ```powershell
   ./infrastructure/scripts/bind-domain.ps1 -Environment prod -Domain leonsqueercalendar.com
   ```
   It shows the three Cloudflare DNS records to add (TXT + CNAME for the bare domain, set to **DNS only**,
   and a proxied `www` record that a Cloudflare redirect rule sends to the bare domain). Then it waits for Azure's
   free certificate.

8. **Check:** open https://leonsqueercalendar.com/#/admin, sign in, add a test event, then open the site in a private
   window. The event should appear there within a few seconds, read from the snapshot.

9. **Google:** in [Search Console](https://search.google.com/search-console), add a *Domain* property for
   `leonsqueercalendar.com`, verify it with the TXT record it gives you (add it at Cloudflare), and submit
   `https://leonsqueercalendar.com/sitemap.xml`. Do the same in Bing Webmaster Tools (it can import from Search
   Console).

## Day to day

- **Deploy:** push to `main`. Infrastructure changes go in `infrastructure/main.bicep` and deploy the same way.
  Don't deploy `main.bicep` by hand without `API_IMAGE` set, or the API is swapped for a placeholder image.
- **Run the bot now:** use "Check now" in the admin page, or
  `az containerapp job start -n caj-lqc-prod-bot -g rg-lqc-prod`.
- **Logs:** Azure portal › `ca-lqc-prod-api` (or the job) › Monitoring › Log stream / Logs.
- **Free allowance left:** portal › SQL database `events` › Overview › "Free amount remaining". If it runs out,
  the database pauses until the 1st: the public site keeps working from the snapshot, but admin pages don't.
- **Backups:** Azure SQL keeps 7 days of point-in-time restore. Deleted images can be undeleted for 7 days.
  Deleting the resource group deletes the data too.
- **Old events:** events (and their images) are deleted a month after they're over. It happens when you open the site as an
  admin, at most once a day. Repeating events stay until a month after their last date. Change it with `Events:KeepMonths`
  in `backend/Events.Api/appsettings.json` (0 = never delete). The API's logs list every event it deleted.
- **Schema changes:** the app creates its tables when the database is empty (`EnsureCreated`), but it won't add
  new columns to an existing Azure SQL database. Before changing a model, switch to EF Core migrations.

## Search engines

- When the live site is built, `frontend/seo` makes a page per event (`/events/...`), per venue and per category, plus
  `/events/`, `/this-weekend/` and the sitemap, from the published calendar. Nothing is made in coming-soon mode.
- `.github/workflows/refresh-pages.yml` rebuilds them every morning. To do it now: Actions > Refresh event pages > Run
  workflow. A new event is on the calendar at once, but gets its page at the next refresh or deploy.
- After launch: add the site to Search Console (step 9 above) and submit the sitemap once. Google's Rich Results Test
  (https://search.google.com/test/rich-results) shows whether an event's page is read correctly.

## Floods and attacks (DDoS)

What protects the site already:
- Azure filters network-level floods in front of all its services, at no cost.
- The API never runs more than one small copy, so a flood can slow the admin pages but not scale up the bill.
- Only signed-in admins can wake the database. Everyone else calling the API gets the published snapshot.
- Limits (`Services/RequestLimits.cs`): 120 requests a minute per visitor; contact form 5 messages an hour per
  visitor and 20 an hour in total.

**If the site is being flooded:** Cloudflare dashboard > leonsqueercalendar.com
1. SSL/TLS > Overview: set the mode to **Full (strict)**.
2. DNS > Records: switch the `@` CNAME from *DNS only* to **Proxied**. Traffic then goes through Cloudflare's free
   DDoS protection.
3. If it goes on: Security > Settings > **Under Attack Mode**.

Switch `@` back to *DNS only* afterwards: Azure can only renew the site's certificate while the name points
straight at it.

**Not covered until the files are on R2 (next section):** the storage account (`data/*.json` and `images/*`) is reached
at its own Azure address, which Cloudflare can't sit in front of. Downloads past 100 GB a month are billed (about $0.09 per GB), there is no
automatic stop, and the budget email can arrive hours late. Emergency stop, which also blanks the calendar:
`az storage account update -n <stlqcprod...> -g rg-lqc-prod --allow-blob-public-access false`
(the next deploy, or the same command with `true`, turns it back on).

## Public files on Cloudflare R2

Images and calendar data can live in Cloudflare R2 instead of Azure: downloads from R2 are free, and Cloudflare can limit
them per visitor. Nothing changes until step 5.

1. **Turn on R2:** Cloudflare dashboard > Storage & databases > R2 > Overview, and go through its checkout.
2. **Make the bucket** `lqc-prod-public` (no jurisdiction). In its Settings:
   - *Custom Domains* > Add > `files.leonsqueercalendar.com` > Connect Domain. Wait until it says Active.
   - *CORS Policy* > Add > JSON tab:
     ```json
     [
       {
         "AllowedOrigins": ["https://leonsqueercalendar.com", "https://*.azurestaticapps.net"],
         "AllowedMethods": ["GET", "HEAD"],
         "MaxAgeSeconds": 3600
       }
     ]
     ```
   - Leave the *Public Development URL* (r2.dev) off.
3. **Make a key:** R2 > Overview > API Tokens > Manage > Create Account API token: *Object Read & Write*, only the bucket
   `lqc-prod-public`, no expiry. Keep the page open: the secret is shown once. Never put it in a file or a chat.
4. **Copy the files.** Put the account id (on R2 > Overview) in `r2AccountId` in
   `infrastructure/environments/prod.bicepparam`, then in PowerShell, from the repository root:
   ```powershell
   az login
   ./infrastructure/scripts/move-to-r2.ps1 -Environment prod
   ```
   It asks for the key, copies everything, and checks that `files.leonsqueercalendar.com` answers as it should.
   Then add the key to GitHub: Settings > Environments > prod > secrets `R2_ACCESS_KEY_ID` and `R2_SECRET_ACCESS_KEY`.
5. **Switch:** `param useR2 = true` in the same file, and push. When it's deployed, check the calendar and a flyer, and add
   an event with an image. To go back: `useR2 = false` and push (changes made meanwhile stay in R2).
6. **Catch up and close Azure:** run `move-to-r2.ps1` once more (it copies only what's missing), then set
   `param azureFilesPublic = false` and push. The old copies stay in Azure, but nobody can download them.
7. **Limit downloads per visitor:** Cloudflare > leonsqueercalendar.com > Security > Security rules > Create rule > Rate
   limiting rule: URI Path *starts with* `/`, 50 requests per 10 seconds, action Block for 10 seconds. (Only `files.` and `www.`
   go through Cloudflare, so that's all it applies to.)

## Adding a staging environment later

1. Copy `infrastructure/environments/prod.bicepparam` and `prod.bootstrap.bicepparam` to `staging.*` and set
   `environmentName = 'staging'` and its domain, e.g. `staging.leonsqueercalendar.com`. A Static Web App can bind a
   subdomain with a CNAME record; `bind-domain.ps1` handles the bare domain, so add a subdomain in the portal or
   with `az staticwebapp hostname set --hostname staging.leonsqueercalendar.com`.
2. To keep staging off Google, give staging builds a `robots.txt` with `Disallow: /`.
3. Add `staging` to the `environment` options in `.github/workflows/deploy.yml`.
4. Run `bootstrap.ps1 -Environment staging`, add the `staging` GitHub environment's variables and secrets, deploy
   it from the Actions tab (Run workflow › staging), then `first-setup.ps1 -Environment staging -SkipImport`.

Each environment gets its own resource group, database, storage and site. The SQL free offer allows 10 free
databases per subscription, all in the same region.
