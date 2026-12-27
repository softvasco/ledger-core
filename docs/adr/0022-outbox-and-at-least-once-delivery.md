# 22. An outbox in the append, delivered at least once

Date: 2026-12-19

## Status

Accepted

## Context

Other services need to hear about accounts and transfers: account opened, transfer completed, transfer failed. Publishing to Service Bus after the append commits has two gaps. If the process dies between the commit and the publish, the event is in the ledger and nobody hears about it. If the publish goes first and the commit fails, they hear about something that never happened. A distributed transaction across the database and the broker isn't on offer with Service Bus, and I wouldn't want one anyway.

## Decision

- Integration events go into outbox-kit's `outbox_messages` table in the same transaction as the events that raise them. On PostgreSQL they hang off the events insert in one statement (a data-modifying CTE with `where exists (select 1 from appended)`), because the batch commits even when the version check fails. On SQL Server they're one more insert in the append batch, after the version check has already returned on a conflict.
- A relay from outbox-kit runs in every API instance. It claims a batch with a lease, sends each message, then marks it sent. The claim uses `SKIP LOCKED` on PostgreSQL and `READPAST` on SQL Server, so instances don't wait on each other.
- It marks after sending, not before. A relay that dies between the two leaves a sent message unmarked, and once its lease runs out another relay sends it again. Marking first would turn the same crash into a lost message.
- The outbox id goes out as the Service Bus `MessageId` and doesn't change between attempts. Consumers drop an id they've already handled. That's the whole deduplication story; I didn't turn on duplicate detection on the topic, because its window (20 seconds in the emulator config) is shorter than the default claim (30 seconds), so a resend after a crash would get through anyway.
- The stream id is the ordering key, and a failed send stops the batch, so one account's messages don't overtake each other.
- After ten failed sends a message is parked (dead-lettered in the table) instead of blocking the rest. `/health` goes degraded, not unhealthy, when the relay stalls or the oldest pending message is over five minutes old: the ledger still takes money while messages wait.

## Consequences

- Delivery is at least once. `RelayCrashTests` shows both crashes against PostgreSQL and the Service Bus emulator: a relay that hangs after sending leads to two copies with one `MessageId`, and one that hangs before sending leaves the message for the next relay, which sends it once.
- The worst case for a duplicate is one claim duration after a crash, and the worst case for latency is the same. A shorter claim means faster recovery and more risk of a slow send being taken over while it's still running; 30 seconds is the default until a metric says otherwise.
- The outbox table lives in the ledger database and grows with every event. outbox-kit has a retention service (`AddOutboxRetention`) that deletes old sent rows; the API doesn't register it yet, so for now sent rows stay.
- Later (2026-12-20): the API now registers it. Sent rows go after seven days (`Outbox:Retention:RetainFor`), checked hourly, with a partial index on `dispatched_at` so the delete doesn't scan. Parked rows are never deleted by it; someone has to look at them first.
- Later (2026-12-23): the relay's claim has its own indexes, over pending rows only. Before that it read the whole table on every poll, a week of sent rows included. outbox-kit [measured a claim](https://github.com/softvasco/outbox-kit/blob/main/docs/performance.md) with 200,000 sent rows at 93 ms without them and 6 ms with them on SQL Server, 39 and 3 on PostgreSQL. The price is two more index writes per message, inside the append lock.
- Later (2026-12-27): sent messages are marked ten at a time. A message is still marked after its send, so nothing is lost, but a relay that dies can resend up to ten instead of one. The consumer here has an inbox, so that costs it ten lookups. outbox-kit [measured](https://github.com/softvasco/outbox-kit/blob/main/docs/performance.md) the database side of the relay at 4 times faster on PostgreSQL and 6 on SQL Server. `Outbox:MarkBatchSize` sets it back to 1.
- Consumers have to be idempotent. That's a rule for anyone reading `ledger.events`, and it's in the README.
