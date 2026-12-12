# Performance

Numbers for the PostgreSQL and SQL Server event stores and for the SQL Server read model, from `benchmarks/LedgerCore.Benchmarks`. Both event stores run the same three benchmarks from one base class; the read model ones are [further down](#read-model-on-sql-server). They are a baseline to compare later changes against, not a claim about production throughput.

## Results

| Benchmark | PostgreSQL | SQL Server | PostgreSQL allocated | SQL Server allocated |
|---|---:|---:|---:|---:|
| Append one event to a new stream | 0.844 ms | 2.401 ms | 9.38 KB | 15.42 KB |
| Append ten events in one call | 2.909 ms | 2.491 ms | 34.91 KB | 22.46 KB |
| Read a stream of 1,000 events | 2.084 ms | 5.458 ms | 737.5 KB | 1152.88 KB |

Setup:

- AMD Ryzen 7 7840HS, 8 cores, Windows 11
- .NET 10.0.15 (10.0.14 for the first runs), BenchmarkDotNet 0.15.8, 3 warmup and 15 measured iterations
- PostgreSQL 18 (alpine image) and SQL Server 2022 (`mssql/server:2022-latest`) in Docker 29.7.2 on the same laptop, started by Testcontainers

The table is from 2026-12-09 (.NET 10.0.15), after both appends became one batch. The SQL Server appends had a spread of about 0.5 ms in that run. Before the change, main on the same day gave 2.017 ms and 2.851 ms for the PostgreSQL appends. On 2026-10-26 the PostgreSQL numbers were a little slower than the first run on 2026-10-05 (1.789 ms for one event then). Same code and machine, so compare the two engines within one run, not across dates.

## What the numbers say

An append is a fixed number of round trips whatever the batch size: open a pooled connection, begin, take the append lock, check the stream version, insert the batch, commit. Callers that have several events for the same stream should hand them over in one call.

That only held for PostgreSQL at first. The SQL Server store sent one insert per event, and ten events took 10.579 ms against 4.670 ms for one. Then it inserted the whole batch in one `insert ... select ... order by`, and ten events took 5.074 ms. The `order by` is there because SQL Server only promises identity values in a given order for an insert with a select and an order by, and positions inside one append must follow the versions.

A single append on SQL Server cost about 1.9 ms more than on PostgreSQL on 2026-10-26. It wasn't `sp_getapplock`: it was five round trips of about 0.7 ms each to SQL Server in Docker on this machine. Since 2026-12-09 the SQL Server append is one batch (lock, version check, insert from one `OPENJSON` parameter, commit), one event takes 2.401 ms and ten take 2.491 ms. See [where the 43 ms went](#where-the-43-ms-went) for what that did to transfers.

PostgreSQL got the same change: the lock, the version check and the inserts go in one `NpgsqlBatch` without an explicit transaction, which PostgreSQL runs as one implicit transaction, and each insert only writes if the stream ends right before it. One event went from 2.017 ms to 0.844 ms. Ten events stayed at about 2.9 ms, so there the inserts themselves are the cost, not the round trips.

The append lock makes appends run one at a time across all streams, on both engines. The transfers load test below measures it on SQL Server: about 300 appends a second while the lock was held across round trips, and at least 675 (135 transfers of five appends) since the append is one batch. That is plenty for this project. The reason for the lock is in the post on [append order](https://softvasco.github.io/2026/10/event-store-append-order/).

Reading 1,000 events takes about 1.9 µs per event on PostgreSQL and 4.7 µs on SQL Server, JSON deserialization included. SQL Server keeps the event JSON in `nvarchar(max)`, which is UTF-16, so mostly ASCII JSON comes back at about twice the bytes, and the read allocates about 1.15 KB per event against 0.73 KB. With snapshots every 100 events (the default), loading an account reads at most 99 events after the snapshot, so the gap is small in practice.

The databases run in Docker on the same machine, so network latency is close to zero. Against a database on another host, every round trip adds to the append time.

## Read model on SQL Server

`SqlServerReadModelBenchmarks` fills the EF Core read model with one account and 1,000 deposits, one an hour, then times the three reads the API makes.

| Benchmark | LINQ per call | Compiled | LINQ allocated | Compiled allocated |
|---|---:|---:|---:|---:|
| Get the balance | 0.963 ms | 0.780 ms | 77.96 KB | 71.27 KB |
| First statement page (50 lines) | 2.056 ms | 1.421 ms | 126.02 KB | 104.41 KB |
| Statement page for a date range late in the history | 2.283 ms | 1.631 ms | 131.53 KB | 104.27 KB |

Run on 2026-10-30, same laptop and versions as above, both columns in the same evening.

The three reads now use `EF.CompileAsyncQuery`. EF Core caches translated queries anyway, but it still has to build the expression tree and look it up in that cache on every call; a compiled query skips both. That took about 0.18 ms off the balance lookup and about 0.63 ms off a statement page, which runs two queries (the account's currency, then the lines). The first run was noisy (BenchmarkDotNet flagged two of the three as bimodal), so read the gains as roughly a fifth to a third, not to the microsecond.

The optional date filters became `from == null || occurred_at >= from` inside the compiled query, so there is one plan whatever filters a caller sends. That costs nothing here: the primary key (account, version) narrows every statement read to one account before the dates are checked, and the date range is only a little slower than the first page. I didn't add an index on `occurred_at` for the same reason. It would start to matter for accounts with many thousands of lines and a narrow range, and these numbers don't show that yet.

## Transfers through the API

`benchmarks/LedgerCore.LoadTest` gets a token from Keycloak with the `ledger-dev` client, opens two accounts per client, puts money in the first one, and then has each client post transfers of 0.01 EUR one after another, each with its own `Idempotency-Key`. I wrote it by hand like the mcp-kit one instead of using NBomber, which needs a commercial licence outside personal use. k6 would also do. All I need is throughput and three percentiles.

| Clients | Transfers/s | p50 ms | p95 ms | p99 ms | Not 201 |
|---:|---:|---:|---:|---:|---|
| 1 | 22 | 42.78 | 61.22 | 75.79 | 0 |
| 8 | 53 | 146.47 | 196.70 | 228.91 | 0 |
| 32 | 61 | 507.32 | 627.71 | 708.98 | 0 |
| 8, all on one pair of accounts | 117 | 48.28 | 118.42 | 148.08 | 409: 1139 of 1600 |

Run on 2026-12-09: same laptop, .NET 10.0.15, the API in Release on SQL Server 2022 in Docker, Keycloak 26.6 in Docker, 200 transfers per client after 30 warm-up transfers. The API runs with `RateLimiting__PermitLimit=1000000`, because every client uses the same `ledger-dev` token and would otherwise share its 600 calls a minute.

- On the happy path, a transfer appends five times (`Requested`, the withdrawal, `SourceDebited`, the deposit, `Completed`; ADR 0011) and stores its idempotency key. Throughput stops at about 60 transfers a second whatever the number of clients, which is about 300 appends a second. That fits the single append lock per database (ADR 0014): more clients only make the queue longer, and the median goes from 43 ms to 507 ms.
- When every client moves money between the same two accounts, 1139 of 1600 transfers get a 409: two transfers read the same account version and the second append fails the optimistic concurrency check. Nothing is lost or doubled (the 409 is the API saying "retry"), but a client hammering one account sees mostly conflicts. Throughput looks higher only because a 409 returns early.

### Where the 43 ms went

With one client, SQL Server's own numbers (`sys.dm_exec_query_stats` after 200 transfers) put every statement under 1 ms, and the slowest, reading an account's events after its snapshot, at 0.78 ms. The time was in the round trips. A `select 1` from the API's machine to SQL Server in Docker takes 0.71 ms here, and a transfer made about 40 of them. Each append made five (begin, `sp_getapplock`, version check, insert, commit), and four of those ran while it held the append lock. So the lock was held for about 3 ms of network time per append, and that is the ceiling: 5 appends x 3 ms is about 15 ms of lock per transfer, so at most about 65 transfers a second.

The append is now one T-SQL batch: it takes the lock, checks the version, inserts the events from one JSON parameter through `OPENJSON` and commits. It returns the version it found, so a conflict needs no extra query. The lock is now held only while SQL Server works.

| Clients | Before: transfers/s | Before: p50 ms | After: transfers/s | After: p50 ms | After: p95 ms |
|---:|---:|---:|---:|---:|---:|
| 1 | 26 | 37.87 | 37 | 26.17 | 33.46 |
| 8 | 59 | 127.63 | 124 | 60.20 | 96.10 |
| 32 | 59 | 511.86 | 135 | 228.31 | 289.86 |

Both runs on 2026-12-09, back to back on a fresh database, same setup as above. The ceiling more than doubles ([write-up](https://softvasco.github.io/2026/12/one-round-trip-under-the-append-lock/)). One client still makes about 20 round trips per transfer (loading three accounts, the idempotency key, the read model), so on a database in another data centre the gap would be larger, not smaller.

To run it, start SQL Server and Keycloak (README, Quickstart), then the API with the rate limit raised, then:

```bash
dotnet run -c Release --project benchmarks/LedgerCore.LoadTest -- --clients 1,8,32 --transfers 200 --warmup 30
dotnet run -c Release --project benchmarks/LedgerCore.LoadTest -- --clients 8 --transfers 200 --warmup 30 --shared
```

## Running them

```bash
dotnet run -c Release --project benchmarks/LedgerCore.Benchmarks -- --filter '*'
```

Needs Docker. Each benchmark starts its own database container, so a full run takes a few minutes. `--filter '*EventStore*'` runs only the event stores (`*SqlServerEventStore*` or `*PostgresEventStore*` for one engine), and `--filter '*ReadModel*'` only the read model.
