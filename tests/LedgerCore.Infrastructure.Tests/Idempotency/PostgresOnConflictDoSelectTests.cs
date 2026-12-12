using LedgerCore.Infrastructure.EventStore.Postgres;
using LedgerCore.Infrastructure.PersonalData;
using LedgerCore.Infrastructure.Tests.EventStore;
using Npgsql;
using Testcontainers.PostgreSql;

namespace LedgerCore.Infrastructure.Tests.Idempotency;

public sealed class Postgres19Fixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:19-alpine").Build();

    public NpgsqlDataSource DataSource { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        await _container.StartAsync();
        DataSource = NpgsqlDataSource.Create(_container.GetConnectionString());
        var store = new PostgresEventStore(
            DataSource, new SomethingHappenedSerializer(), new PersonalDataProtector(new InMemoryPersonalDataKeys()));
        await store.CreateSchemaAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await DataSource.DisposeAsync();
        await _container.DisposeAsync();
    }
}

// PostgreSQL 19 can return the winner from the same statement; 18, which the store targets, can't
public class PostgresOnConflictDoSelectTests(Postgres19Fixture fixture) : IClassFixture<Postgres19Fixture>
{
    private static readonly byte[] Fingerprint = [7, 7, 7];
    private static readonly TimeSpan BlockedTimeout = TimeSpan.FromSeconds(10);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_cte_insert_or_select_still_misses_a_key_committed_while_it_waited()
    {
        var rows = await ClaimWhileAnotherCommitsAsync(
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
            """);

        Assert.Empty(rows);
    }

    [Fact]
    public async Task On_conflict_do_select_returns_the_key_committed_while_it_waited()
    {
        var rows = await ClaimWhileAnotherCommitsAsync(
            """
            insert into idempotency_keys (key, fingerprint, claimed_at)
            values (@key, @fingerprint, now())
            on conflict (key) do select
            returning key
            """);

        Assert.Single(rows);
    }

    private async Task<List<string>> ClaimWhileAnotherCommitsAsync(string sql)
    {
        var key = Guid.CreateVersion7().ToString();
        await using var first = await fixture.DataSource.OpenConnectionAsync(Token);
        await using var transaction = await first.BeginTransactionAsync(Token);
        await using (var hold = new NpgsqlCommand(
            "insert into idempotency_keys (key, fingerprint, claimed_at) values (@key, @fingerprint, now())", first, transaction))
        {
            AddKey(hold, key);
            await hold.ExecuteNonQueryAsync(Token);
        }

        await using var second = await fixture.DataSource.OpenConnectionAsync(Token);
        await using var claim = new NpgsqlCommand(sql, second);
        AddKey(claim, key);
        var rows = ReadKeysAsync(claim);

        await WaitUntilBlockedAsync(second.ProcessID);
        await transaction.CommitAsync(Token);
        return await rows;
    }

    private static void AddKey(NpgsqlCommand command, string key)
    {
        command.Parameters.AddWithValue("key", key);
        command.Parameters.AddWithValue("fingerprint", Fingerprint);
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

    private async Task WaitUntilBlockedAsync(int pid)
    {
        await using var probe = fixture.DataSource.CreateCommand(
            "select count(*) from pg_stat_activity where pid = @pid and wait_event_type = 'Lock'");
        probe.Parameters.AddWithValue("pid", pid);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Token);
        deadline.CancelAfter(BlockedTimeout);

        while ((long)(await probe.ExecuteScalarAsync(deadline.Token))! == 0)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(20), deadline.Token);
        }
    }
}
