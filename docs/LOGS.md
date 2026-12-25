# Reading the API's logs (Azure)

Since Dec 25, 2026 the API writes each log entry as **one line of JSON** in Azure (Development still prints the
usual readable lines). Before that, every line of a multi-line entry became its own row, so the error under a
message like "Failed to send contact message" was in separate rows.

Each entry holds: `Timestamp` (UTC), `LogLevel`, `Category` (which part of the API), `Message`, `Exception` (the full
error, inner errors included), `State` (the message's values) and `Scopes`, which carry the request's `TraceId` and
`RequestPath`.

**Where:** Azure portal → Container App **ca-lqc-prod-api** → Monitoring → **Logs** (switch to KQL mode if asked).

## Recent errors and warnings, readable

```kusto
ContainerAppConsoleLogs_CL
| where ContainerAppName_s == "ca-lqc-prod-api"
| extend e = parse_json(Log_s)
| where tostring(e.LogLevel) in ("Error", "Critical", "Warning")
| project TimeGenerated, Level = tostring(e.LogLevel), Category = tostring(e.Category),
          Message = tostring(e.Message), Exception = tostring(e.Exception)
| order by TimeGenerated desc
```

## Contact form

```kusto
ContainerAppConsoleLogs_CL
| where ContainerAppName_s == "ca-lqc-prod-api" and Log_s has "contact"
| extend e = parse_json(Log_s)
| project TimeGenerated, Level = tostring(e.LogLevel), Message = tostring(e.Message)
| order by TimeGenerated desc
```

A failed send reads like:
`Failed to send contact message: Email to smtp.gmail.com:587 failed while signing in (as seattlequeercalendar@gmail.com): AuthenticationException: 535: 5.7.8 Username and Password not accepted... | Gmail didn't accept the username or app password: make a new app password and update EMAIL_PASSWORD.`

- **while connecting** → the server couldn't be reached (network, port, TLS).
- **while signing in** → the account or app password was refused (5.7.8 wrong/revoked app password, 5.7.9 needs an app
  password, 5.7.0/5.7.14 Google blocked the sign-in: check the account's security alerts).
- **while sending** → Gmail refused the message itself (the reply says why).

New app password: Google account (2-Step Verification on) → myaccount.google.com/apppasswords → put it in the GitHub
`prod` environment secret **EMAIL_PASSWORD** → re-run the deploy workflow.

## Event bot ("To review" → Check now)

Each run logs a start line, one line per location (the same text as "Details of the last check" on the To review
screen; problems are warnings) and a summary when it ends:
`Event bot run 42 finished: All locations (manual) in 38s: 12 pages read, 9 events found, 1 problem. Details: …`
(the whole details text is in that one entry). Every entry of a run carries its `BotRunId` in Scopes. Who pressed
Check now, and every Add / Dismiss / Dismiss all on that screen, are logged too.

Last runs' results:

```kusto
ContainerAppConsoleLogs_CL
| where ContainerAppName_s == "ca-lqc-prod-api" and Log_s has "Event bot run" and Log_s has "finished"
| extend e = parse_json(Log_s)
| project TimeGenerated, Level = tostring(e.LogLevel), Message = tostring(e.Message)
| order by TimeGenerated desc
```

Everything from one run (put its number in place of 42):

```kusto
ContainerAppConsoleLogs_CL
| where ContainerAppName_s == "ca-lqc-prod-api" and Log_s has "Event bot run 42"
| extend e = parse_json(Log_s)
| project TimeGenerated, Level = tostring(e.LogLevel), Message = tostring(e.Message)
| order by TimeGenerated asc
```

Only the problems, across runs:

```kusto
ContainerAppConsoleLogs_CL
| where ContainerAppName_s == "ca-lqc-prod-api" and Log_s has "Event bot run"
| extend e = parse_json(Log_s)
| where tostring(e.LogLevel) == "Warning"
| project TimeGenerated, Message = tostring(e.Message)
| order by TimeGenerated desc
```

## One request, from the error a visitor got

Error responses carry a `traceId` like `00-24df3c0dbacce5b1326b141bb44d203b-111d011536993eae-00`. The middle part is
the request's TraceId:

```kusto
ContainerAppConsoleLogs_CL
| where Log_s has "24df3c0dbacce5b1326b141bb44d203b"
| project TimeGenerated, Log_s
```

## Entries written before the change (one row per line)

Show every row around a time, in order:

```kusto
ContainerAppConsoleLogs_CL
| where ContainerAppName_s == "ca-lqc-prod-api"
| where TimeGenerated between (datetime(2026-12-25 20:20:04) .. datetime(2026-12-25 20:20:08))
| order by _timestamp_d asc
| project TimeGenerated, Log_s
```
