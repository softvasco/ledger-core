# LedgerCore

[![ci](https://github.com/softvasco/ledger-core/actions/workflows/ci.yml/badge.svg)](https://github.com/softvasco/ledger-core/actions/workflows/ci.yml)
[![codeql](https://github.com/softvasco/ledger-core/actions/workflows/codeql.yml/badge.svg)](https://github.com/softvasco/ledger-core/actions/workflows/codeql.yml)
[![zap api scan](https://github.com/softvasco/ledger-core/actions/workflows/zap.yml/badge.svg)](https://github.com/softvasco/ledger-core/actions/workflows/zap.yml)
[![.NET 10](https://img.shields.io/badge/.NET-10-512BD4)](global.json)
[![license](https://img.shields.io/github/license/softvasco/ledger-core)](LICENSE)

An event-sourced, double-entry banking ledger in .NET 10. Every movement debits one account and credits another, nothing is ever updated in place, and any balance can be rebuilt from the events that produced it.

The domain model, the event store (PostgreSQL or SQL Server), commands and queries, transfers, read models, the HTTP API with its back office, and the quality gates are in place, and releases publish container images. Account and transfer events now go out to Service Bus through an outbox built on [outbox-kit](https://github.com/softvasco/outbox-kit).

![The back office: an account's balance and every event that produced it](docs/images/admin-account-history.png)

## Why

In a lot of banking software the balance is a column that gets overwritten, and the audit trail is a separate table you hope is complete. When a number looks wrong, working out how it got there is slow and painful.

A ledger built on events turns that around. The events are the record, the balance is derived from them, and the history is the same thing as the audit. Double entry adds the rule that money never appears or disappears: for every posting, debits equal credits.

This repo is my take on how that should look in modern .NET, without a framework hiding the interesting parts.

## Features

Done:
- `Money` and `Currency` value objects: no mixing currencies, no amounts finer than the currency settles in, banker's rounding on multiplication.
- `Iban` with per-country length and mod-97 check, and a strongly typed `AccountId` (time-ordered v7 Guid).
- `Account` aggregate (open, freeze, unfreeze, close) built from its events on a small aggregate root with versioning.
- Journal entries of two or more postings that must balance in every currency, checked with FsCheck property tests ([ADR-0004](docs/adr/0004-double-entry-bookkeeping-model.md)).
- Business rule failures come back as `Result` with stable error codes; exceptions are kept for bugs ([ADR-0003](docs/adr/0003-results-for-business-rule-failures.md)).
- Event store on a single table: optimistic concurrency per stream, and a global position that readers can follow without skipping a late commit. It runs on PostgreSQL or SQL Server and both pass the same contract tests. Positions come from an identity column that is assigned before commit, so appends take a lock first: an advisory lock on PostgreSQL, `sp_getapplock` on SQL Server.
- Snapshots every N events (100 by default). They are only a cache: a missing or unreadable snapshot just means a longer replay.
- Benchmarks for appends, stream reads and the SQL Server read model, with the results in [docs/performance.md](docs/performance.md). One append takes about 0.8 ms on PostgreSQL and 2.4 ms on SQL Server, each a single round trip; a 50-line statement page about 1.4 ms with compiled EF Core queries.
- Commands and queries through a small hand-written dispatcher, one handler per message ([ADR-0007](docs/adr/0007-own-command-and-query-dispatcher.md)). Commands run through tracing, logging and validation behaviors; validation reports every error at once.
- Deposit and Withdraw with the balance kept on the account stream, so two racing withdrawals can't both pass the funds check ([ADR-0006](docs/adr/0006-balance-on-the-account-stream.md)).
- Read models fed by a projection runner that follows the store's global position, with a checkpoint per projection ([ADR-0012](docs/adr/0012-catch-up-projections-with-checkpoints.md)). On SQL Server, balances and statement lines are tables written with EF Core, each event committing its rows and the checkpoint together ([ADR-0013](docs/adr/0013-ef-core-for-the-sql-server-read-model.md)).
- Rebuilding a read model without a restart: `POST /admin/projections/{name}/rebuild` empties it and replays the store in the background, and a GET on the same route shows how far it has got. Off unless `Admin:Enabled` is true ([ADR-0015](docs/adr/0015-rebuilding-a-projection-in-place.md)).
- `GET /accounts/{id}/statement`: deposits and withdrawals, oldest first, with the balance after each. The cursor is the stream version, so a deposit that lands between two pages doesn't shift the next one.
- `GET /accounts?page=2&pageSize=25`: accounts ordered by IBAN with the total. This one uses page numbers instead of a cursor, because the back office shows "page 2 of 7" and there are far fewer accounts than statement lines.
- `GET /accounts/{id}/history`: every event stored for the account, oldest first, with the same version cursor. It reads the event stream itself, not a read model, so an audit view never shows something the projection made up or hasn't reached yet.
- A Blazor back office (`src/LedgerCore.Admin`) that reads everything through the API: the account list a page at a time, and a page per account with its balance and the event timeline. The pages render statically on the server with paging in the query string ([ADR-0017](docs/adr/0017-static-server-rendering-for-the-back-office.md)), and they have bUnit tests against a fake HTTP handler, so they run without the API. Operators sign in through OpenID Connect and the pages check a `roles` claim (`ledger-viewer` or `ledger-operator`), so Keycloak and Entra ID work the same way ([ADR-0018](docs/adr/0018-oidc-sign-in-for-the-back-office.md)).
- Bearer tokens on every route under `/accounts` and `/transfers`. Services get scopes (`ledger.read`, `ledger.write`) and people get roles (`ledger-viewer`, `ledger-operator`), and three policies accept either; only an operator can rebuild a read model. The back office forwards the operator's access token and swaps it for a new one shortly before it expires, so a five-minute token doesn't turn into 401s halfway through a page ([ADR-0019](docs/adr/0019-bearer-tokens-on-the-api-scopes-for-services-roles-for-people.md)). A test walks every mapped route and fails if one has no policy.
- Account endpoints on a minimal API. Every error is an RFC 9457 problem with a stable `code` to branch on, for example a 409 with `account.insufficient_funds` when a withdrawal is more than the balance ([ADR-0008](docs/adr/0008-problem-details-for-every-error.md)).
- An OpenAPI 3.1 document at `/openapi/v1.json` that lists every status an endpoint can answer, and a Scalar UI at `/scalar` in development.
- `Idempotency-Key` on every POST: a retry gets the stored response back, the same key with another body is a 422 ([ADR-0009](docs/adr/0009-idempotency-keys-for-post.md)). It is an endpoint filter, so callers that run the endpoint in-process get it too ([ADR-0010](docs/adr/0010-idempotency-as-an-endpoint-filter.md)).
- A fixed-window rate limit per client on `/accounts` and `/transfers`, from the built-in middleware. Over the limit is a 429 problem with `code` `rate_limited` and a `Retry-After` header; the limits come from `RateLimiting:PermitLimit` and `RateLimiting:Window` (600 a minute by default). The client is the token's subject, so two services behind one proxy get their own windows and one service spread over several addresses gets one. A request with no token is counted by its remote address, which behind a proxy needs forwarded headers. Health checks are never limited.
- Transfers between accounts run as a process manager over the two account streams: debit the source, credit the destination, and give the money back if the destination refuses ([ADR-0011](docs/adr/0011-transfers-as-a-process-manager.md)). `POST /transfers` answers 201 with the final status, or the refusing account's problem plus a `transferId` to read it back from `GET /transfers/{id}`. A retry with the same `Idempotency-Key` gets the first answer and moves the money once.
- Telemetry from `LedgerCore.ServiceDefaults`: OpenTelemetry traces, metrics and logs for ASP.NET Core, HttpClient, the runtime and every command (`LedgerCore.Application` spans), sent over OTLP when `OTEL_EXPORTER_OTLP_ENDPOINT` is set. `/health` runs every check, `/alive` only the liveness one, and neither shows up in traces.
- Ledger metrics on the `LedgerCore.Application` meter: `ledger.transfers` counts transfers that reached a final status, tagged `completed`, `failed` or `compensated`, so its rate is transfers per second; `ledger.projection.lag` is the time in seconds from an event occurring to a read model applying it, tagged with the projection. A rebuild records no lag, because the events it replays are old by design.
- Outbox metrics on the `OutboxKit` meter: `outbox.messages.oldest_pending.age` is how far the relay is behind, `outbox.messages.pending` how many messages wait, and `outbox.dispatch.latency` the time from the commit to the send. The two gauges read the table every 15 seconds (`Outbox:Backlog:Interval`).
- Integration events (`ledger.account.opened.v1`, `ledger.transfer.completed.v1`, `ledger.transfer.failed.v1`) are written to an `outbox_messages` table by the same statement that appends the events, so a message exists only if its events do. A relay from outbox-kit runs in every API instance, claims batches from that table and sends them to the `ledger.events` topic, retrying with exponential backoff and parking a message after ten failed sends. Delivery is at least once, so consumers should drop a message id they've already handled; tests kill the relay on either side of the send to show it, and [ADR 22](docs/adr/0022-outbox-and-at-least-once-delivery.md) has the reasoning. It only runs with both `ConnectionStrings:Ledger` and `ConnectionStrings:ServiceBus` set; the `Outbox` section tunes it (`Outbox:BatchSize`, `Outbox:Retry:MaxAttempts` and so on). `/health` reports degraded when the relay stops finishing batches or the oldest pending message is over five minutes old. Sent rows are deleted after seven days and the activity consumer's handled ids after fourteen (`Outbox:Retention:RetainFor`, `Inbox:Retention:RetainFor`).
- An activity consumer in the API reads the `activity` subscription and keeps a feed per account in `account_activity`: a line when an account opens, a debit and a credit for each completed transfer. It records every message id in an `inbox_messages` table in the same transaction as the feed lines and completes the message only after the commit, so a copy the relay sent twice writes nothing the second time ([ADR 23](docs/adr/0023-an-inbox-for-the-activity-consumer.md)). A message whose payload it can't read goes to the dead-letter queue on the first delivery instead of the tenth, with an error log and a `ledger.messages.dead_lettered` count to alert on.
- Webhooks for finished transfers, from an Azure Function (`src/LedgerCore.Functions`, isolated worker) with its own filtered subscription. Each POST is signed the [Standard Webhooks](https://www.standardwebhooks.com) way. While the receiver is down the function leaves the message locked, so the ten tries take about ten minutes instead of a few seconds, and an HTTP function replays the ones that ended up in the dead-letter queue ([ADR 24](docs/adr/0024-transfer-webhooks-in-an-azure-function.md)). The tests run it in the Azure Functions image against the Service Bus emulator.
- What counts as the API contract, which changes break it, and how a v2 would sit next to v1: [docs/api.md](docs/api.md).
- What goes out on the `ledger.events` topic, its subscriptions, and the retry and dead-letter policy on both sides: [docs/messaging.md](docs/messaging.md).
- Nine gates before a merge (warnings as errors, an 80% coverage floor, layer rules, .NET 11, gitleaks, an 85% mutation score on the domain, CodeQL, a ZAP API scan, Conventional Commit PR titles). What each checks and how to run it locally: [docs/quality.md](docs/quality.md).

Coming next:
- v1.0.0, cut by release-please.

## Architecture

```mermaid
flowchart LR
    client[API client] --> api[LedgerCore.Api<br/>minimal APIs]
    api --> app[LedgerCore.Application<br/>commands and queries]
    app --> domain[LedgerCore.Domain<br/>aggregates, value objects, events]
    app --> ports{{ports}}
    infra[LedgerCore.Infrastructure] -. implements .-> ports
    infra --> es[(PostgreSQL or SQL Server<br/>event store)]
    infra --> rm[(SQL Server<br/>read models)]
    infra --> bus[[Azure Service Bus]]
```

The Domain project has no dependencies at all. Application talks to the outside world only through interfaces it owns, and Infrastructure implements them.

## Design decisions

All twenty-four are in [docs/adr](docs/adr/README.md). The ones I would ask about in a review:

- [Event sourced](docs/adr/0002-event-sourcing-for-the-ledger.md), on [my own store](docs/adr/0005-own-event-store-on-postgresql.md) rather than Marten or KurrentDB: append order, the global position and snapshots are the interesting part, so they are written here.
- [One append lock per database](docs/adr/0014-postgresql-and-sql-server-behind-the-same-ports.md), because identity values commit out of order and a reader following the global position would skip one for good. It caps throughput, and `docs/performance.md` says by how much.
- [The balance lives on the account stream](docs/adr/0006-balance-on-the-account-stream.md), so two racing withdrawals hit a version conflict instead of both passing the funds check against a read model.
- [Transfers are a process manager](docs/adr/0011-transfers-as-a-process-manager.md) with their own stream, not one transaction over two accounts. Each step is saved before the next, and a refused credit pays the source back.
- [Read models catch up with a checkpoint each](docs/adr/0012-catch-up-projections-with-checkpoints.md), stored with the projection's data, and are rebuilt in place from the API ([ADR-0015](docs/adr/0015-rebuilding-a-projection-in-place.md)).
- [Idempotency keys as an endpoint filter](docs/adr/0010-idempotency-as-an-endpoint-filter.md), so in-process callers get them too. On PostgreSQL the claim reads the winner in a second statement, because one insert-or-select statement can miss a key committed while it waited (`PostgresClaimSnapshotTests`).
- [My own dispatcher](docs/adr/0007-own-command-and-query-dispatcher.md) instead of MediatR: two classes of about sixty lines, and they throw on a duplicate handler instead of picking the last one.
- [Crypto-shredding](docs/adr/0020-crypto-shredding-for-personal-data-in-events.md) for GDPR erasure: personal fields are encrypted per account, and forgetting someone deletes a key, not history.

## How a command and a query flow

```mermaid
sequenceDiagram
    participant C as Caller
    participant D as CommandDispatcher
    participant B as Behaviors<br/>tracing, logging, validation
    participant H as WithdrawHandler
    participant R as AccountRepository
    participant S as Event store
    participant P as Projection
    participant Q as QueryDispatcher

    C->>D: Withdraw(accountId, 40.50 EUR)
    D->>B: run behaviors in order
    B->>H: valid command
    H->>R: load account
    R->>S: snapshot + later events
    H->>H: Account.Withdraw (funds check)
    H->>R: save
    R->>S: append at expected version
    H-->>C: Result with the new balance
    S-->>P: events in global order
    P->>P: fold into AccountSummary
    C->>Q: GetAccount(accountId)
    Q-->>C: summary as of the projection's checkpoint
```

The write side answers from the account stream, so a withdrawal never sees a stale balance. The read side catches up after the append and can lag behind it; a query returns whatever the projection has seen so far.

## How a transfer runs

```mermaid
stateDiagram-v2
    [*] --> Requested: POST /transfers
    Requested --> SourceDebited: source withdrawal accepted
    Requested --> Failed: source refuses
    SourceDebited --> Completed: destination deposit accepted
    SourceDebited --> Compensated: destination refuses, money back on the source
    SourceDebited --> SourceDebited: refund refused too, stays open for a person
    Completed --> [*]
    Failed --> [*]
    Compensated --> [*]
```

Each arrow is one event on the transfer's own stream, saved before the next step starts, so after a crash `TransferProcessManager` picks up at the last recorded state. A refused debit is `Failed` because no money moved. A refused credit is `Compensated` because the source was paid back. If the refund is refused as well, the transfer stays `SourceDebited` and the error is thrown rather than hidden ([ADR-0011](docs/adr/0011-transfers-as-a-process-manager.md)).

## Quickstart

With Docker running, one command starts the API, the back office and everything they need, and prints the dashboard link:

```bash
dotnet run --project src/LedgerCore.AppHost
```

What it starts is under [Everything with .NET Aspire](#everything-with-net-aspire). To run only the API, with Keycloak as the one container:

```bash
dotnet build
dotnet test
docker run -d -p 8080:8080 -e KC_BOOTSTRAP_ADMIN_USERNAME=admin -e KC_BOOTSTRAP_ADMIN_PASSWORD=admin \
  -v "$PWD/src/LedgerCore.AppHost/keycloak:/opt/keycloak/data/import:ro" \
  quay.io/keycloak/keycloak:26.6 start-dev --import-realm
dotnet run --project src/LedgerCore.Api
```

Without a connection string the API keeps everything in memory. The Keycloak container loads the same `ledger` realm the AppHost uses, and in Development the API trusts it on port 8080. Every route except `/health` and the OpenAPI document needs a token, so get one for the local `ledger-dev` client first (it acts as an operator):

```bash
curl -s http://localhost:8080/realms/ledger/protocol/openid-connect/token \
  -d grant_type=client_credentials -d client_id=ledger-dev -d client_secret=ledger-dev
```

Then run the requests in [LedgerCore.Api.http](src/LedgerCore.Api/LedgerCore.Api.http) from VS Code (REST Client) or Visual Studio. The first one fetches the token and the rest send it. They cover each endpoint, a retried deposit, the main errors and a call with no token. Scalar at http://localhost:5174/scalar still lists every endpoint, and the OpenAPI document declares the `Bearer` scheme they ask for.

### Everything with .NET Aspire

```bash
dotnet run --project src/LedgerCore.AppHost
```

The AppHost starts SQL Server, the Service Bus emulator with the `ledger.events` topic and its `audit` and `activity` subscriptions, and the API once both are up, and prints a link to the Aspire dashboard with their logs, traces and metrics. The API gets the same `ConnectionStrings:Ledger` and `ConnectionStrings:ServiceBus` it reads without Aspire, so nothing in it knows about the AppHost. Add `--Storage:Provider PostgreSql` to run the event store on PostgreSQL instead. It also starts the Azure App Configuration emulator and passes it as `ConnectionStrings:AppConfig`: any key under `Ledger:` (say `Ledger:RateLimiting:PermitLimit`) overrides the API's appsettings at start-up, and the emulator starts empty, so nothing changes until you add one. Secrets work the same way from Key Vault when `ConnectionStrings:KeyVault` holds a vault URI (a secret named `Ledger--ConnectionStrings--Ledger` becomes `ConnectionStrings:Ledger`). There's no Key Vault emulator from Microsoft, so locally secrets stay in user secrets or environment variables ([ADR-0021](docs/adr/0021-settings-from-app-configuration-secrets-from-key-vault.md)). And it starts Keycloak with a local `ledger` realm and the Blazor back office (`src/LedgerCore.Admin`), which only talks to the API. Sign in at http://localhost:5175 as `viewer` or `operator` (the password is the user name); `nobody` has no role and lands on the no-access page.

![The accounts list in the back office, signed in as operator](docs/images/admin-accounts.png)

The dashboard shows every resource the AppHost started, and one trace per request across the back office and the API. A request that publishes an event carries on in the same trace: the relay's send and the activity consumer's handling hang off the command that saved the message. Opening an account page is one admin span with two API calls under it, the summary and then the history:

![Aspire dashboard with SQL Server, the Service Bus emulator, Keycloak, the API and the back office running](docs/images/aspire-resources.png)

![One trace: the back office page calling GET /accounts/{id} and GET /accounts/{id}/history on the API](docs/images/aspire-trace.png)

Opening an account is one trace from the request to the consumer. Most of its 0.98 seconds is the message waiting in the outbox for the relay's next poll:

![One trace: POST /accounts, the OpenAccount command, the relay sending ledger.account.opened.v1 and the consumer processing it](docs/images/aspire-outbox-trace.png)

### From the images

Each release publishes the API and the back office to GHCR, tagged with the version and `latest`. These two run on the chiseled `aspnet` base image as a non-root user and listen on 8080. The API refuses to start without `Auth__Authority` and `Auth__Audience`:

```bash
docker run -p 5080:8080 -e Auth__Authority=https://id.example.com/realms/ledger -e Auth__Audience=ledger-api \
  ghcr.io/softvasco/ledger-core-api:latest
```

The webhook function has an image too, `ledger-core-functions`, on the Azure Functions host. [docs/messaging.md](docs/messaging.md#running-it-locally) shows how to run it.

### On Azure

`deploy/azure` has Bicep for Azure Container Apps, with managed identities instead of passwords. It builds and lints in CI but has never been deployed, since there is no subscription behind this repo. The steps are in [docs/deploying.md](docs/deploying.md).

### With Docker Compose

`compose.yaml` has SQL Server, PostgreSQL and the Azure Service Bus emulator, with local-only passwords. Start only what you need.

#### On SQL Server

```bash
docker compose up -d sqlserver
docker compose exec sqlserver /opt/mssql-tools18/bin/sqlcmd -C -S localhost -U sa -P 'Ledger_dev_1' -Q "create database ledger"

export ConnectionStrings__Ledger='Server=localhost,14333;Database=ledger;User Id=sa;Password=Ledger_dev_1;TrustServerCertificate=true'
export Storage__Provider=SqlServer
dotnet run --project src/LedgerCore.Api
```

The API creates its tables on start. Balances and statements come from SQL Server tables that survive a restart (`GET /accounts/{id}/statement`).

#### On PostgreSQL

```bash
docker compose up -d postgres

export ConnectionStrings__Ledger='Host=localhost;Port=15432;Database=ledger;Username=postgres;Password=ledger'
export Storage__Provider=PostgreSql
dotnet run --project src/LedgerCore.Api
```

On PostgreSQL the read model is still in memory and replays the events on start. What differs between the two engines, and why, is in [ADR-0014](docs/adr/0014-postgresql-and-sql-server-behind-the-same-ports.md).

#### Service Bus emulator

```bash
docker compose up -d servicebus
```

It starts SQL Server too, which it uses for its own state, and creates the topic `ledger.events` with two subscriptions, `audit` for you to read and `activity` for the API's consumer, from [deploy/servicebus/config.json](deploy/servicebus/config.json). Wait for "Emulator Service is Successfully Up" in `docker compose logs servicebus`. The emulator is for local development only and its image tag is `latest`, as Microsoft publishes it.

Needs the .NET 10 SDK, and Docker for the databases, the AppHost and the PostgreSQL and SQL Server tests (Testcontainers starts them).

## License

MIT
