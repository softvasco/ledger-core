# 25. Container Apps, from Bicep

Date: 2026-12-31

## Status

Accepted

## Context

Releases publish three images: the API, the back office and the webhook function. Up to now nothing said how they'd run together anywhere but a laptop.

The API isn't a plain web app. The outbox relay and the activity consumer run inside it, so it has to be up when nobody is calling. The function is the opposite, with nothing to do most of the day.

## Decision

Azure Container Apps, described in Bicep under `deploy/azure`. It takes the images as they are and runs the function natively, and there's no cluster to look after. AKS would do the same with a lot more to own.

- **Two templates.** An app can't start before its image is in the registry and its identity has a user in the database, and neither of those is an ARM resource. So `platform.bicep` goes first, a few commands fill the gap, and `apps.bicep` goes last. That rules out a single `azd up`.
- **No passwords or connection strings.** Each app has its own identity. The API can send to the topic and read its own subscription, nothing else on the bus. Shared keys are off on Service Bus and storage, and SQL only takes Entra sign-in. Two secrets are left, the webhook key and the back office's client secret, and both stay in Key Vault.
- **The function owns the Service Bus namespace.** That's more than I'd like. Its scaler has to read the length of the subscription, and the receiver role can't.
- **One replica for the API.** (Two since [ADR 26](0026-a-database-lock-around-the-sql-server-read-model.md).) Zero would stop the relay. Two would apply the same events twice to the SQL Server read model, which takes a single writer ([ADR 13](0013-ef-core-for-the-sql-server-read-model.md)).
- **Topics and filters come from the emulator's `config.json`**, loaded by the template, so what I test against is what gets created. One thing differs: in Azure a new subscription starts with a `$Default` rule that accepts everything, and rules add up. The first filter takes that name to replace it. Without that the function would get account events too, fail to read them and dead-letter them.

## Consequences

- None of it has run in Azure. CI builds and lints the templates, which catches a wrong property but not a missing role or a quota.
- During a deployment the old and the new API overlap for a moment, so the read model can have two writers then. The second one fails on a primary key and tries again. A lock in the database is the real fix, and [ADR 26](0026-a-database-lock-around-the-sql-server-read-model.md) adds it.
- The back office keeps its cookie keys in the container. A new version signs everyone out.
- Traces and logs go to Application Insights through the platform's OpenTelemetry agent. It can't take metrics there, so the outbox and ledger metrics need another destination.
- The SQL firewall lets in any Azure address, and the Entra-only sign-in is the guard. A virtual network with private endpoints is the next step for anything real.
