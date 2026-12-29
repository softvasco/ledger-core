# 24. Transfer webhooks in an Azure Function

Date: 2026-12-29

## Status

Accepted

## Context

Someone outside our network may want to know that a transfer completed or failed, and won't be reading our Service Bus. The usual answer is a webhook: an HTTP POST to an address they give us.

The hard part is the other side being slow or down. The activity consumer lives in the API ([ADR 23](0023-an-inbox-for-the-activity-consumer.md)), and a partner that takes ten seconds to answer has no business holding anything there.

## Decision

A separate project, `LedgerCore.Functions`, with one function on its own `webhooks` subscription. It runs on the isolated worker, scales on the length of the subscription and costs nothing while no transfers happen. The subscription only lets the two transfer types through, so an account event never wakes it.

What happens to the message depends on the answer:

| Answer | What the function does |
|---|---|
| 2xx | Completes the message. |
| 408, 429, 5xx, no connection, no answer in 10 seconds | Leaves the message alone. It comes back when its one minute lock runs out. |
| Anything else, redirects included | Dead-letters it as `RefusedByReceiver`, with the status. |
| Never sent, because the payload can't be read | Dead-letters it as `UnreadablePayload`. |

Leaving the message alone looks like a mistake in the code, so it has a comment. Throwing is what the samples do, but then the host abandons the message and Service Bus delivers it again straight away: 0.2 seconds later when I tried it on the emulator. Ten deliveries are gone in seconds, and a partner that restarts for a minute loses the event to the dead-letter queue. Waiting for the lock spreads the same ten over about ten minutes, with nothing to schedule or store.

The request follows [Standard Webhooks](https://www.standardwebhooks.com): an id, a timestamp and an HMAC-SHA256 signature in the headers, so a receiver can check it with a library that exists. The id is the message id. It's the same on every try, which is what the receiver needs to drop repeats.

Dead-lettered webhooks are sent again by a person, through an HTTP function with a key. It posts straight from the dead-letter queue. Putting the messages back on the topic would be simpler, but every other subscription would get the event again. Nothing replays them on a timer: a refusal needs someone to fix something first.

There's no inbox on this side. The POST can't be in a transaction with one, so it would only move the gap: a crash after the partner's 200 sends the event again either way.

## Consequences

- One receiver for the whole ledger, from `Webhooks:Url`. A list of partners, each with an address and a secret, needs a table and one message per partner, so that one of them being down doesn't resend to the others.
- An outage of more than about ten minutes ends in the dead-letter queue, and needs a replay.
- While a message waits for its lock nothing marks it as failed, only a warning in the log with the delivery count.
- A 404 from a partner in the middle of a deploy is final. I'd rather dead-letter it than call a wrong address ten times.
- The tests run the build output in the image Azure uses, against the Service Bus emulator. One of them waits a real minute for the lock.
