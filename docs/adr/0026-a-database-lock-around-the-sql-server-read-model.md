# 26. A database lock around the SQL Server read model

Date: 2027-01-01

## Status

Accepted

## Context

The SQL Server read model took one writer ([ADR 13](0013-ef-core-for-the-sql-server-read-model.md)), so the API ran as one replica. During a deployment the old and the new one still overlap, and I had assumed the worst case was a primary key error and a retry.

It was worse than that. An instance that read the checkpoint, stalled and then saved could put an older position over a newer one. The next pass replayed events whose statement lines were already there, failed on the key, and kept failing on every pass after it.

## Decision

- **The checkpoint only moves from the position it was read at.** It's an EF Core concurrency token, so the late writer fails and its rows roll back with it. This is what keeps the data right.
- **One instance writes at a time.** A projection with shared rows implements `ISharedProjection`. The runner tries its lock on each pass and skips the projection when another instance has it. A rebuild waits for the lock, because skipping it would mean doing nothing.
- **The lock is `sp_getapplock` owned by a session**, on a connection kept for it. If the process dies the connection goes, and SQL Server drops the lock. There's no expiry time to tune.

I looked at electing a leader that keeps the lock for as long as it lives. It saves two round trips on each pass, but then something has to notice a leader that hangs. Locking each pass has nothing to watch.

## Consequences

- The API can run more than one replica on SQL Server, and the Bicep now allows two.
- An idle instance takes and releases a lock five times a second.
- If the lock's connection drops in the middle of a pass, two instances can write for a moment. The checkpoint stops the late one.
- The status of a rebuild still lives in the memory of the instance that ran it. With two replicas, asking for it can reach the other one and get a 404.
- PostgreSQL doesn't need any of this yet: each instance keeps its own summaries in memory.
