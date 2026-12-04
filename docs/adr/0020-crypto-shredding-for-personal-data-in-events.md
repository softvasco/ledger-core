# 20. Crypto-shredding for personal data in events

Date: 2026-12-03

## Status

Accepted

## Context

GDPR gives a person the right to have their personal data erased. The ledger keeps its history as an append-only event stream (ADR 0002), and changing or deleting old events would break the guarantee the rest of the design relies on: replaying a stream always gives the same account.

Today the only personal data the ledger stores is the IBAN. It's in `AccountOpened`, in account snapshots, and in the account read models. There is no customer aggregate yet: an account is opened with an IBAN and a currency, nothing else.

The money side can't be erased anyway. Balances, deposits and transfers are bookkeeping records with their own retention rules. What has to go is what ties them to a person.

## Decision

- Personal data is stored encrypted, with one key per data subject, and forgetting a subject means deleting their key. The events stay as they were written; without the key the personal fields in them can't be read.
- Until there is a customer aggregate the subject is the account, so the key is per account. When customers arrive, the key moves to the customer and accounts point to it.
- Encryption happens where events and snapshots are stored, not in the domain. `Account` keeps working with an `Iban`; the stored JSON holds `pii:v1:` followed by base64 of the nonce, ciphertext and tag.
- AES-256-GCM, a random 96-bit nonce per value, and the subject id as associated data, so a value copied into another account's event fails to decrypt instead of reading as another person's IBAN. The `v1` prefix leaves room to change the algorithm without guessing what old values are.
- Keys live behind `IPersonalDataKeys`. Deleting a key leaves a tombstone, and asking for a key of a forgotten subject throws, so new data for that subject can't be written readable again.
- Once the key is gone, a replay still rebuilds the account, its balance and its history, with the IBAN unknown. The read models drop the IBAN of a forgotten account in the same command that deletes the key.

## Consequences

- Reading a stream needs the subject's key first. The event store fetches it once per stream, since a stream belongs to one account.
- Keys must not end up in the same backups as the events. If they do, restoring a backup brings a deleted key back. The in-memory key store is for tests and local runs only; the database-backed one goes in its own schema so it can be backed up and restored on its own terms.
- Integration events already carry no IBAN (ADR 0016), so nothing published to the broker needs shredding.
- Search by IBAN can't use the encrypted value. If it's ever needed it will be a keyed hash (HMAC) next to the encrypted value, with the same key lifetime.
- Streams written before this change hold a plain IBAN in `AccountOpened`, and the reader accepts both. Those are local and demo streams today, so they're reset rather than migrated. A real deployment would need a one-off migration that encrypts them in place, the only time stored events get rewritten.
