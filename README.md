# LedgerCore

LedgerCore is a USD banking and payments platform built with ASP.NET Core 10, EF Core, PostgreSQL 17, and React with TypeScript. It supports internal account transfers, external settlement booking, approvals, scheduled payments, reconciliation, and administrative operations.

## Run locally

Docker Compose starts PostgreSQL and the API, serves the built React dashboard, applies migrations, and seeds fictional accounts.

```sh
docker compose up --build
```

Check that the API can reach PostgreSQL by opening [the health endpoint](http://localhost:5080/health). A ready instance returns `{"status":"ready"}`.

Open [LedgerCore on localhost](http://localhost:5080). The demo identity selector includes a customer, a beneficiary, a reviewer, an approver, and an administrator. Use **New transfer** and **Use demo beneficiary** to try a transfer. A payment of at least $10,000 enters the approval queue. Switch identities to review and then approve it.

For local development with a PostgreSQL database already running, set the API environment variables below and run the API. In a second terminal run `npm ci` and `npm run dev` in `web`. Vite forwards API requests to port 5080.

```powershell
$env:ASPNETCORE_ENVIRONMENT = 'Development'
$env:Demo__Enabled = 'true'
$env:ConnectionStrings__Ledger = 'Host=localhost;Database=ledgercore;Username=ledgercore;Password=ledgercore'
dotnet run --project src/LedgerCore.Api --urls http://localhost:5080
```

Development demo authentication accepts local demo identities and seeds balances. Use a separate disposable database for it. The Production configuration registers JWT authentication exclusively.

## Banking workflows

- Customer accounts belong to one application user. The account ID is the destination for transfers. Customers can see outgoing items and incoming posted items for their own accounts.
- Standard payments post immediately or at the scheduled time. Payments of $10,000 or more need separate reviewer and approver decisions. Scheduled and approved payments check funds at posting time. Failed posting and rejection are recorded and notified.
- Administrators provision application users by the OIDC `sub` claim, assign roles, disable access, open accounts, and view the audit trail. The platform leaves external identity provisioning to the OIDC provider.
- Administrators can record externally settled funds using a unique settlement reference. Booking requires independent review and approval and credits the customer account against the external settlement clearing account.
- Administrators can reconcile a UTC statement window using a JSON array such as `[{"paymentId":"<payment UUID>","amount":12500}]`. Amounts are integer cents. Reports identify match counts, missing references, and amount differences and are saved for review.
- The dashboard shows available balances, 30-day cash flow, transaction filters, role-specific queues, and in-app notifications.

## Architecture

| Decision | Rationale |
| --- | --- |
| Modular monolith and one PostgreSQL database | A single database transaction commits payment state, accounting, balance projection, audit events, and notifications together. The API and UI share an origin. |
| Integer USD cents and paired journal | Every posting stores one debit and one credit with the same amount. A PostgreSQL trigger applies both balance changes. Constraints reject overdrawn customer accounts and invalid amounts. Deferred triggers require posted payments to match their journal. Journal and audit rows are append-only. |
| Serializable transactions | PostgreSQL detects conflicting reads and writes. The API retries serialization failures, deadlocks, and relevant unique-key races with bounded jitter. An exhausted retry budget returns HTTP 503. |
| Request idempotency | POST payment endpoints require an `Idempotency-Key`. The durable unique key is scoped to the requester. Identical normalized payloads replay the existing payment with its current state. A changed payload returns HTTP 409. Keep the same key after a timeout. External settlement references are independently unique across administrators. |
| Workflow authorization | The API checks active membership and role on protected operations. The requester, reviewer, and approver must be different people. Recording external settlement is separate from approving it. |
| Database-backed scheduler | Each replica checks due payments every five seconds. A transaction rechecks state before posting. Concurrent schedulers cannot post the same payment twice. |
| Correlated telemetry | ASP.NET Core request IDs, structured console logs, transaction and posting spans, and audit trace IDs correlate activity. Azure Container Apps can collect console logs through its environment. |

The platform books internal transfers and already-settled external funds. Payment-rail connectivity, settlement verification with providers, FX, and regulatory controls for handling live funds require additional integrations and review.

## Verification

Use a **fresh demo database** for the integration suite. It exercises authentication, role and account access, concurrent idempotency, overspend protection, approval and rejection, scheduling, reporting, reconciliation, and administration. The load runner mixes unique writes and duplicate requests against the same two accounts, then reports throughput and percentile latency.

```sh
node tests/integration.mjs
node tests/load.mjs
psql -h localhost -p 55433 -U ledgercore -d ledgercore -v ON_ERROR_STOP=1 -f tests/invariants.sql
```

Tests default to `http://127.0.0.1:5080`. Set `LEDGER_URL` to target a different disposable demo instance. Tune the load runner with `LEDGER_REQUESTS` and `LEDGER_CONCURRENCY`. The database checks recompute every account balance from journal entries and verify that the full ledger sums to zero.

The [CI workflow](.github/workflows/ci.yml) builds both applications, exercises a fresh PostgreSQL service, and saves API logs. See the [Azure deployment guide](infra/README.md) for deployment inputs and database roles.
