using LedgerCore.Application.Idempotency;
using LedgerCore.Infrastructure.Idempotency;
using LedgerCore.Infrastructure.Tests.EventStore;
using Npgsql;

namespace LedgerCore.Infrastructure.Tests.Idempotency;

// why the store reads the winner in a second statement instead of one insert-or-select query
public class PostgresClaimSnapshotTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static readonly byte[] Fingerprint = [7, 7, 7];
    private static readonly TimeSpan BlockedTimeout = TimeSpan.FromSeconds(10);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task One_statement_insert_or_select_misses_a_key_committed_while_it_waited()
    {
        var key = Guid.CreateVersion7().ToString();
        var (connection, first) = await BeginClaimAsync(key);
        await using var _ = connection;

        await using var second = await fixture.DataSource.OpenConnectionAsync(Token);
        await using var query = new NpgsqlCommand(
            """
            with claimed as (
                insert into idempotency_keys (key, fingerprint, claimed_at)
                values (@key, @fingerprint, now())
                on conflict (key) do nothing
                returning key
            )
            select key from claimed
            union all
            select key from idempotency_keys where key = @key
            """, second);
        query.Parameters.AddWithValue("key", key);
        query.Parameters.AddWithValue("fingerprint", Fingerprint);
        var rows = ReadKeysAsync(query);

        await WaitUntilBlockedAsync(second.ProcessID);
        await first.CommitAsync(Token);

        // the conflict check saw the committed row, the select still read the snapshot from before it
        Assert.Empty(await rows);
    }

    [Fact]
    public async Task The_store_sees_a_key_committed_while_its_claim_waited()
    {
        var key = Guid.CreateVersion7().ToString();
        var (connection, first) = await BeginClaimAsync(key);
        await using var _ = connection;

        var store = new PostgresIdempotencyStore(fixture.DataSource, new IdempotencyOptions(), TimeProvider.System);
        var claim = store.ClaimAsync(key, Fingerprint, Token);

        await WaitUntilAnotherSessionIsBlockedAsync();
        await first.CommitAsync(Token);

        Assert.Equal(IdempotencyClaim.InProgress, await claim);
    }

    private async Task<(NpgsqlConnection Connection, NpgsqlTransaction Transaction)> BeginClaimAsync(string key)
    {
        var connection = await fixture.DataSource.OpenConnectionAsync(Token);
        var transaction = await connection.BeginTransactionAsync(Token);
        await using var insert = new NpgsqlCommand(
            "insert into idempotency_keys (key, fingerprint, claimed_at) values (@key, @fingerprint, now())", connection, transaction);
        insert.Parameters.AddWithValue("key", key);
        insert.Parameters.AddWithValue("fingerprint", Fingerprint);
        await insert.ExecuteNonQueryAsync(Token);
        return (connection, transaction);
    }

    private static async Task<List<string>> ReadKeysAsync(NpgsqlCommand command)
    {
        var keys = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(Token);
        while (await reader.ReadAsync(Token))
        {
            keys.Add(reader.GetString(0));
        }

        return keys;
    }

    private Task WaitUntilBlockedAsync(int pid)
    {
        var probe = fixture.DataSource.CreateCommand(
            "select count(*) from pg_stat_activity where pid = @pid and wait_event_type = 'Lock'");
        probe.Parameters.AddWithValue("pid", pid);
        return WaitForAsync(probe);
    }

    // the store opens its own connection, so any session waiting on a lock here is its claim
    private Task WaitUntilAnotherSessionIsBlockedAsync() =>
        WaitForAsync(fixture.DataSource.CreateCommand(
            "select count(*) from pg_stat_activity where wait_event_type = 'Lock' and pid <> pg_backend_pid()"));

    private static async Task WaitForAsync(NpgsqlCommand probe)
    {
        await using var _ = probe;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Token);
        deadline.CancelAfter(BlockedTimeout);

        while ((long)(await probe.ExecuteScalarAsync(deadline.Token))! == 0)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(20), deadline.Token);
        }
    }
}
