# GuestFlow

Guest request handling for resort hotels, on Azure.

A guest scans the QR code in their room and writes a request in their own language ("the air conditioning is not working", "two more towels please"). The request is routed to the right department with a priority and a one-line Turkish summary, appears on that department's live board, and is escalated if nobody picks it up in time. Personal data is anonymized automatically after the stay.

**Live demo:** https://app-guestflow-3btysp.azurewebsites.net (staff pages need an access key)

## Architecture

```mermaid
flowchart LR
    G[Guest phone<br/>QR → /r/token] -->|form post| W[Web app<br/>ASP.NET Core + Blazor<br/>App Service]
    W -->|save| DB[(Azure SQL)]
    W -->|photo| B[(Blob Storage)]
    W -->|request id| Q[[Service Bus<br/>queue: triage]]
    Q --> F[Function app<br/>Flex Consumption]
    F -->|classify| L[LLM<br/>department, priority,<br/>Turkish summary]
    F --> DB
    T((Timers)) --> F
    S[Staff board<br/>Blazor Server] -->|poll 3s| W
    KV[Key Vault] -.->|secrets via<br/>managed identity| W & F
    W & F -.-> AI[Application Insights]
```

| Concern | How |
|---|---|
| Hosting | App Service (Linux) for the web app, Azure Functions (Flex Consumption) for background work |
| Data | Azure SQL (serverless, free offer, auto-pause) through EF Core; SQLite locally |
| Messaging | Service Bus queue between submission and triage; at-least-once delivery handled by idempotent processing |
| Secrets | Key Vault references; no secret is in code, config files or pipeline variables |
| Identity | One user-assigned managed identity for both apps; SQL, Service Bus and Storage accept only Entra auth (SQL passwords, SAS keys and storage shared keys are disabled) |
| Observability | Application Insights for both apps (requests, dependencies, exceptions, custom logs) |
| Infrastructure | `infra/main.bicep`, one command, least-privilege role assignments |

## Design decisions

- **Save first, queue second.** A request is committed to the database before it is queued. If the queue is down the request is still on the board as *Received*, and a timer re-queues anything stuck. The opposite order could lose a guest's request.
- **Idempotent triage.** Service Bus Basic delivers at least once and has no duplicate detection. Triage only acts on requests still in *Received*, so a second delivery is a no-op and the model is not called twice.
- **The model is never trusted blindly.** Output is constrained by a JSON schema and validated again in code. If the model is unavailable, times out or returns anything off-schema, the request is routed to the front office with the original text and flagged on the board. A daily call cap bounds cost; past it, keyword rules take over. Guest text is treated as data, not instructions.
- **Concurrency.** Two staff claiming the same request at the same time: one wins, the other gets a clear conflict message. Enforced with an optimistic concurrency token that works on both SQL Server and SQLite.
- **QR tokens, not room numbers.** The guest page is addressed by a 128-bit random token, so nobody can file requests for other rooms by guessing numbers. Tokens can be rotated. Submissions are rate-limited per token.
- **KVKK / GDPR.** Resolved requests keep guest-identifying data (text, name, photo) for a configurable period (30 days by default), then a nightly job anonymizes them; operational facts (room, department, timings) stay for reporting. A storage lifecycle rule is the safety net for photos.
- **Escalation.** Each priority has a claim window (5 min urgent ... 2 h low). An unclaimed request is escalated one level per window, up to two levels.
- **Guest page without JavaScript.** Static server rendering and a plain multipart form: it works on any phone on hotel Wi-Fi. Only the staff board is interactive.
- **Board refresh by polling.** The board polls every 3 seconds so it reflects changes made by either app. Azure SignalR Service would push instead; at this scale polling is simpler and has no extra cost.

## Project layout

```
src/
  GuestFlow.Domain          entities and rules (request lifecycle, SLA, anonymization, room tokens)
  GuestFlow.Application     use cases (submit, triage, claim/resolve, sweeps) and ports
  GuestFlow.Infrastructure  EF Core, Service Bus, Blob Storage, LLM classifier, local stand-ins
  GuestFlow.Web             guest page, staff board, QR codes, minimal API endpoints
  GuestFlow.Functions       queue-triggered triage and timer jobs
tests/
  GuestFlow.Tests           domain and workflow tests against a real relational database (SQLite)
infra/
  main.bicep                all Azure resources and role assignments
```

## Run locally

Requires the .NET 10 SDK. No cloud account needed: without Azure settings the app uses SQLite, an in-process queue, local disk for photos and keyword-based routing.

```bash
dotnet run --project src/GuestFlow.Web
```

Open `/staff/login` (access key `local-dev-key` in Development), then **Odalar / QR** to open a guest page.

To route with the LLM locally, set `Anthropic__ApiKey` as an environment variable or user secret.

```bash
dotnet test
```

## Deploy

```bash
az group create -n rg-guestflow -l swedencentral
az deployment group create -g rg-guestflow -f infra/main.bicep \
  -p adminObjectId=$(az ad signed-in-user show --query id -o tsv) \
     adminLogin=$(az ad signed-in-user show --query userPrincipalName -o tsv)
```

Then, once:

1. Create the database user for the managed identity (as the SQL admin):
   ```sql
   CREATE USER [id-guestflow] FROM EXTERNAL PROVIDER;
   ALTER ROLE db_datareader ADD MEMBER [id-guestflow];
   ALTER ROLE db_datawriter ADD MEMBER [id-guestflow];
   ALTER ROLE db_ddladmin  ADD MEMBER [id-guestflow];
   ```
2. Add the secrets `staff-access-key` and `anthropic-api-key` to the Key Vault.
3. Publish `src/GuestFlow.Web` to the web app and `src/GuestFlow.Functions` to the function app.

The web app applies migrations on startup.
