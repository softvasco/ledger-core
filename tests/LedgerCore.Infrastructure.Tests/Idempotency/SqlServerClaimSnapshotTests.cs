using LedgerCore.Application.Idempotency;
using LedgerCore.Infrastructure.Idempotency;
using LedgerCore.Infrastructure.Tests.EventStore;
using Microsoft.Data.SqlClient;

namespace LedgerCore.Infrastructure.Tests.Idempotency;

// the SQL Server side of the PostgreSQL snapshot test: why the claim's check takes range locks
public class SqlServerClaimSnapshotTests(SqlServerFixture fixture) : IClassFixture<SqlServerFixture>
{
    private const int UniqueConstraintViolation = 2627;

    private static readonly byte[] Fingerprint = [7, 7, 7];
    private static readonly TimeSpan BlockedTimeout = TimeSpan.FromSeconds(10);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Without_hints_insert_where_not_exists_fails_on_a_key_committed_while_it_waited()
    {
        var key = Guid.CreateVersion7().ToString();
        var (connection, first) = await BeginClaimAsync(key);
        await using var _ = connection;

        await using var second = await OpenAsync();
        var insert = InsertIfMissingAsync(second, key, hints: "");

        await WaitUntilBlockedAsync(second.ServerProcessId);
        await first.CommitAsync(Token);

        // read committed snapshot let the check miss the open insert, then the insert itself hit the key
        var error = await Assert.ThrowsAsync<SqlException>(() => insert);
        Assert.Equal(UniqueConstraintViolation, error.Number);
    }

    [Fact]
    public async Task With_updlock_and_serializable_the_check_waits_and_then_inserts_nothing()
    {
        var key = Guid.CreateVersion7().ToString();
        var (connection, first) = await BeginClaimAsync(key);
        await using var _ = connection;

        await using var second = await OpenAsync();
        var insert = InsertIfMissingAsync(second, key, hints: "with (updlock, serializable)");

        await WaitUntilBlockedAsync(second.ServerProcessId);
        await first.CommitAsync(Token);

        Assert.Equal(0, await insert);
    }

    [Fact]
    public async Task The_store_sees_a_key_committed_while_its_claim_waited()
    {
        var key = Guid.CreateVersion7().ToString();
        var (connection, first) = await BeginClaimAsync(key);
        await using var _ = connection;

        var store = new SqlServerIdempotencyStore(fixture.ConnectionString, new IdempotencyOptions(), TimeProvider.System);
        var claim = store.ClaimAsync(key, Fingerprint, Token);

        await WaitUntilAnotherSessionIsBlockedAsync(connection.ServerProcessId);
        await first.CommitAsync(Token);

        Assert.Equal(IdempotencyClaim.InProgress, await claim);
    }

    private async Task<(SqlConnection Connection, SqlTransaction Transaction)> BeginClaimAsync(string key)
    {
        var connection = await OpenAsync();
        var transaction = (SqlTransaction)await connection.BeginTransactionAsync(Token);
        await using var insert = new SqlCommand(
            "insert into dbo.idempotency_keys (idempotency_key, fingerprint, claimed_at) values (@key, @fingerprint, sysdatetimeoffset())",
            connection,
            transaction);
        AddKey(insert, key);
        await insert.ExecuteNonQueryAsync(Token);
        return (connection, transaction);
    }

    private static async Task<int> InsertIfMissingAsync(SqlConnection connection, string key, string hints)
    {
        await using var insert = new SqlCommand(
            $"""
            insert into dbo.idempotency_keys (idempotency_key, fingerprint, claimed_at)
            select @key, @fingerprint, sysdatetimeoffset()
            where not exists (select 1 from dbo.idempotency_keys {hints} where idempotency_key = @key)
            """,
            connection);
        AddKey(insert, key);
        return await insert.ExecuteNonQueryAsync(Token);
    }

    private static void AddKey(SqlCommand command, string key)
    {
        command.Parameters.AddWithValue("@key", key);
        command.Parameters.AddWithValue("@fingerprint", Fingerprint);
    }

    private async Task<SqlConnection> OpenAsync()
    {
        var connection = new SqlConnection(fixture.ConnectionString);
        await connection.OpenAsync(Token);
        return connection;
    }

    private Task WaitUntilBlockedAsync(int sessionId) =>
        WaitForAsync("select count(*) from sys.dm_exec_requests where session_id = @session and blocking_session_id <> 0", sessionId);

    // the store opens its own connections, so whatever waits on the open claim is the store
    private Task WaitUntilAnotherSessionIsBlockedAsync(int holder) =>
        WaitForAsync("select count(*) from sys.dm_exec_requests where blocking_session_id = @session", holder);

    private async Task WaitForAsync(string sql, int sessionId)
    {
        await using var connection = await OpenAsync();
        await using var probe = new SqlCommand(sql, connection);
        probe.Parameters.AddWithValue("@session", sessionId);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Token);
        deadline.CancelAfter(BlockedTimeout);

        while ((int)(await probe.ExecuteScalarAsync(deadline.Token))! == 0)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(20), deadline.Token);
        }
    }
}
