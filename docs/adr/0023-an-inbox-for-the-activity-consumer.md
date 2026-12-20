# 23. An inbox for the activity consumer

Date: 2026-12-20

## Status

Accepted

## Context

[ADR 22](0022-outbox-and-at-least-once-delivery.md) left consumers of `ledger.events` with a rule: drop a message id you've already handled. Until now nothing in the repo read the topic except tests, so the rule was never tried on real code. The first consumer keeps an activity feed per account: one line when it opens, a debit and a credit line for each completed transfer.

Three ways to make it safe against a second copy:

- Natural idempotency: give the feed table a key on (account, message id) and let the second insert fail. On PostgreSQL a unique violation aborts the whole transaction, and the handler would have to tell "already done" apart from a real failure by error code. A message that fails on every delivery for that reason ends up dead-lettered, which looks like a fault when nothing went wrong.
- Broker duplicate detection: the topic's window is shorter than the relay's claim, so a resend after a crash gets through anyway (ADR 22).
- An inbox table: record (message id, consumer) in the same transaction as the handler's writes, and skip the handler when the row is already there.

## Decision

- The consumer uses outbox-kit's inbox. `AccountActivityRecorder` opens a transaction, records the message through `IInbox` (an `ON CONFLICT DO NOTHING` insert on PostgreSQL, `UPDLOCK, HOLDLOCK` on SQL Server), writes the feed lines with the same transaction, then commits. A second copy finds the row and writes nothing.
- It completes the Service Bus message only after the commit. A crash between the two means one more delivery, which the inbox then skips.
- The payload is parsed before a connection is opened. A message it can't read throws, leaves no inbox row, and is retried by the broker until it dead-letters, so a fixed copy with the same id still gets through.
- The feed table keeps its primary key on (account id, message id) as a second guard. It is not what makes redelivery safe; the inbox is.
- The consumer runs in the API process on its own `activity` subscription, and its tables sit in the ledger database. That keeps the quickstart at one database. A real subscriber would be a separate service with its own database, and the code wouldn't change: it takes a `DbDataSource` and an `IInbox`.

## Consequences

- `ActivityConsumerTests` sends the same message id twice through the emulator and gets one feed line and an empty dead-letter queue. With the inbox bypassed, the second copy fails on the primary key until it's dead-lettered, and that test fails.
- Two copies handled at the same moment don't both write: the second waits on the first's inbox row and then skips. The recorder tests run four at once on both engines.
- The inbox grows by one row per message. outbox-kit's `AddInboxRetention` can trim it; it isn't registered yet, for the same reason as the outbox retention in ADR 22.
- Later (2026-12-20): it is now, with the default fourteen days and an index on `handled_at`. A copy of a message that turns up after its id is gone gets handled again, so the window has to outlast any redelivery or requeue.
- A payload that doesn't parse is dead-lettered on its first delivery with the reason `UnreadablePayload`, logged as an error (event 1) and counted in `ledger.messages.dead_lettered`, tagged with the consumer and the reason. Any count above zero is worth an alert. Other failures, like the database being down, still go back to the broker and are retried up to the subscription's `MaxDeliveryCount` (10), because the next delivery might work.
