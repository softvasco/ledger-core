# Messaging

The ledger tells other services about accounts and transfers through one Service Bus topic. This page is for someone writing a consumer: what goes out, where, and what happens when sending or handling fails. The reasoning is in [ADR 22](adr/0022-outbox-and-at-least-once-delivery.md) (sending) and [ADR 23](adr/0023-an-inbox-for-the-activity-consumer.md) (receiving). [ADR 24](adr/0024-transfer-webhooks-in-an-azure-function.md) covers the webhooks.

```mermaid
flowchart LR
    append[Append events] -->|same transaction| outbox[(outbox_messages)]
    outbox --> relay[Relay, one per API instance]
    relay --> topic{{ledger.events}}
    topic --> audit[audit subscription]
    topic --> activity[activity subscription]
    activity --> consumer[ActivityConsumer]
    consumer --> inbox[(inbox_messages + account_activity)]
    topic -->|transfers only| webhooks[webhooks subscription]
    webhooks --> function[TransferWebhooks function]
    function --> partner[Partner's endpoint]
```

## Topic and subscriptions

There's one topic, `ledger.events` (`Messaging:Topic` changes it). Everything the ledger publishes goes there, and a consumer filters by type if it only wants some of it.

| Subscription | Who reads it | Notes |
|---|---|---|
| `audit` | nobody in this repo | Left for you to read with Service Bus Explorer or a script, to see what the ledger sends. |
| `activity` | `ActivityConsumer` in the API | Builds the per-account activity feed. `Messaging:ActivitySubscription` renames it. |
| `webhooks` | `TransferWebhooks` in `LedgerCore.Functions` | Two rules let only `ledger.transfer.completed.v1` and `ledger.transfer.failed.v1` in. A new version needs a rule of its own. |

All three are created by the AppHost and by [deploy/servicebus/config.json](../deploy/servicebus/config.json) for docker compose. A new consumer gets its own subscription: two consumers sharing one would split the messages between them, not each get a copy.

## Message types

| Type (`Subject`) | When | Payload |
|---|---|---|
| `ledger.account.opened.v1` | An account is opened | `accountId`, `currency`, `occurredAt` |
| `ledger.transfer.completed.v1` | Both legs of a transfer are posted | `transferId`, `sourceAccountId`, `destinationAccountId`, `amount`, `currency`, `occurredAt` |
| `ledger.transfer.failed.v1` | A transfer is rejected or compensated | `transferId`, `reason`, `occurredAt` |

The contracts live in `src/LedgerCore.Contracts`, one folder per version. Their JSON schemas are checked in under `tests/LedgerCore.Contracts.Tests/Schemas`, and `PublishedSchemaTests` fails on any change to a published shape, so a change is always a deliberate edit of the snapshot. Adding an optional field stays in the same version; renaming, removing or retyping one means a `V2` record next to the `V1`, both published until every consumer has moved ([ADR 16](adr/0016-integration-events-in-their-own-project.md)).

There's no IBAN or name in any payload on purpose. A consumer that needs one asks the API.

## What a message carries

| Field | Value |
|---|---|
| `MessageId` | The outbox id, a version 7 Guid. The same on every resend of the same message. |
| `Subject` | The type, as in the table above. |
| `ContentType` | `application/json` |
| Body | The contract as camelCase JSON. Amounts are JSON numbers with up to four decimals; read them into a `decimal`, never a `double`. |
| `outbox-ordering-key` | The stream id (the account or transfer), as an application property. |
| `traceparent` | The W3C trace context of the request that made the event, so a consumer's span joins the same trace. |

## Sending: the relay

Integration events are written to `outbox_messages` in the same transaction as the ledger events, so a message exists only if its events do. A relay in every API instance claims batches from that table and sends them.

- A failed send waits 1 second, then 2, 4 and so on, doubling up to 5 minutes (`Outbox:Retry:FirstDelay`, `Outbox:Retry:MaxDelay`).
- After 10 failed sends (`Outbox:Retry:MaxAttempts`) the message is parked in the table and the rest go on. A parked message needs someone to look at it; nothing resends it by itself.
- A failed send stops the rest of its batch, so one stream's messages never overtake each other.
- A claim lasts 30 seconds (`Outbox:ClaimDuration`). A relay that dies mid-batch leaves its messages to the next one when the claim runs out, which is when a duplicate can happen.
- Sent messages are marked ten at a time (`Outbox:MarkBatchSize`), which saves nine round trips to the database out of ten. A relay that dies then sends up to ten messages again instead of one, so a consumer without an inbox may want 1.
- `/health` reports degraded when the relay hasn't finished a batch for a minute or the oldest pending message is over five minutes old.
- `outbox.messages.oldest_pending.age` shows the same wait before it gets that far. Every API instance reads the same table, so take the max across instances, not the sum. The same goes for `outbox.messages.pending`.

So delivery is at least once, and in order per stream as long as the consumer handles one message per stream at a time.

## Receiving: retries and dead letters

The subscriptions use the same Service Bus settings: a lock of one minute and a `MaxDeliveryCount` of 10. Messages live for an hour in the emulator config; set something longer in a real namespace.

`ActivityConsumer` is the pattern to copy:

- It completes a message by hand, only after its own transaction has committed. A crash before the complete means a redelivery, not a lost message.
- It records the `MessageId` in `inbox_messages` in the same transaction as its writes, and skips an id it has seen. That's what makes the redelivery, and the relay's duplicates, harmless.
- A payload it can't read goes straight to the dead-letter queue with the reason `UnreadablePayload`, an error log and a tick on `ledger.messages.dead_lettered`. Retrying the same bytes would only fail nine more times.
- Anything else that throws (the database is down, say) abandons the message, and Service Bus redelivers it after the lock. After 10 deliveries it dead-letters it with `MaxDeliveryCountExceeded`.
- It starts a `process` span from the message's `traceparent` property. The relay sends that property, so the request, the send and the handling are one trace, even when the relay picks the message up minutes later.
- A type it doesn't know is completed and ignored, so publishing a new type never breaks it.

Dead-lettered messages stay in the subscription's dead-letter queue (`activity/$deadletterqueue`) until someone reads them. Alert on `ledger.messages.dead_lettered` and on the dead-letter count, not on the logs.

## Webhooks

`LedgerCore.Functions` is an Azure Functions app (isolated worker) that posts each finished transfer to one address:

```http
POST /hooks
Content-Type: application/json
webhook-id: 019b0000-0000-7000-8000-000000000001
webhook-timestamp: 1798567205
webhook-signature: v1,<base64 HMAC-SHA256>

{"type":"ledger.transfer.failed.v1","timestamp":"2026-12-29T18:00:00+00:00","data":{"transferId":"...","reason":"account.frozen","occurredAt":"2026-12-29T18:00:00+00:00"}}
```

| Setting | Meaning |
|---|---|
| `ServiceBus` | Connection to the namespace. |
| `Webhooks:Url` | Where to post. |
| `Webhooks:Secret` | At least 24 random bytes in base64, with or without `whsec_` in front. Keep it in Key Vault. |
| `Webhooks:Timeout` | How long to wait for an answer, 10 seconds by default. Keep it under the one minute lock. |

For whoever receives it:

- Check the signature before reading the body. It's the [Standard Webhooks](https://www.standardwebhooks.com) one, over `id.timestamp.body`, and there are libraries for most languages.
- Drop a `webhook-id` you've already handled. The same event can come twice, with the same id.
- Answer 2xx quickly and do the work afterwards.
- 408, 429 and 5xx mean "try again", about once a minute and ten times in all. Any other answer is final: the event goes to `webhooks/$deadletterqueue` as `RefusedByReceiver`.

### Replaying

Once the partner has fixed their side, a second function sends the dead-lettered ones again. It needs a function key:

```bash
curl -X POST "https://<app>/api/webhooks/replay?max=20" -H "x-functions-key: <key>"
```

```json
{"delivered":18,"refused":1,"unreadable":0,"receiverUnavailable":false}
```

It takes up to 20 at a time, because Azure cuts an HTTP request off at 230 seconds and each POST can take ten. Call it again until `delivered` is 0. Whatever isn't delivered stays in the queue, at the front, so twenty the partner keeps refusing hide the ones behind them. It stops early if the partner is still down. The `webhook-id` doesn't change, so a partner that did handle the first copy can drop this one.

## Clean-up

Both tables would grow forever, so the API runs outbox-kit's retention services next to the relay and the consumer. Each wakes up hourly and deletes in batches of 1000.

| Table | Deleted after | Setting |
|---|---|---|
| `outbox_messages`, sent rows only | 7 days | `Outbox:Retention:RetainFor` |
| `inbox_messages` | 14 days | `Inbox:Retention:RetainFor` |

A sent row that something else has locked is left for the next run, on both databases. Parked outbox rows are never deleted by it. The inbox window is the one to be careful with: once an id is gone, a late copy of that message is handled again. Fourteen days covers the relay's retries and a dead letter someone requeues a week later; make it longer if your dead letters sit for longer than that.

## Running it locally

The AppHost starts the Service Bus emulator with the topic and its subscriptions. Without Aspire, `docker compose up` does the same from `deploy/servicebus/config.json`. The API only starts the relay and the consumer when both `ConnectionStrings:Ledger` and `ConnectionStrings:ServiceBus` are set; with only the bus it can send nothing, because there's no outbox table in memory.

The function isn't part of the AppHost, because Aspire needs the Azure Functions Core Tools to start one and the rest of the ledger only needs Docker. Each release publishes it as an image, with the function already in the Azure Functions host. Against the emulator from `docker compose up`:

```bash
docker run --rm -p 7071:80 --add-host host.docker.internal:host-gateway \
  -e ServiceBus='Endpoint=sb://host.docker.internal;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;' \
  -e Webhooks__Url=http://host.docker.internal:9000/hooks \
  -e Webhooks__Secret="whsec_$(openssl rand -base64 32)" \
  -e AzureWebJobsSecretStorageType=files \
  ghcr.io/softvasco/ledger-core-functions:latest
```

`Webhooks__Url` is whatever should receive the POST. The replay needs a function key, and a new container has none: mount a `host.json` with one at `/azure-functions-host/Secrets`, as `FunctionsHost` does.

`TransferWebhooksInTheHostTests` runs the build output in the same host next to the emulator. Set `FUNCTIONS_IMAGE` to run the tests against an image, which is what CI does with the one it builds.
