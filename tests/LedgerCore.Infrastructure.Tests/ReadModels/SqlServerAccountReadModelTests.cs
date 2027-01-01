using LedgerCore.Application.Accounts;
using LedgerCore.Application.EventStore;
using LedgerCore.Application.Projections;
using LedgerCore.Domain.Abstractions;
using LedgerCore.Domain.Accounts;
using LedgerCore.Domain.Accounts.Events;
using LedgerCore.Domain.Monetary;
using LedgerCore.Infrastructure.EventStore;
using LedgerCore.Infrastructure.Projections;
using LedgerCore.Infrastructure.ReadModels;
using LedgerCore.Infrastructure.Tests.EventStore;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace LedgerCore.Infrastructure.Tests.ReadModels;

public class SqlServerAccountReadModelTests(SqlServerFixture fixture) : IClassFixture<SqlServerFixture>
{
    private static readonly Iban Iban = Iban.Parse("PT50000201231234567890154");
    private static readonly DateTimeOffset Monday = new(2026, 10, 26, 9, 0, 0, TimeSpan.Zero);

    private readonly AccountId _account = AccountId.From(Guid.CreateVersion7());
    private string _connectionString = "";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Deposits_and_withdrawals_give_the_balance_and_one_statement_line_each()
    {
        var readModel = await NewReadModel();

        await Apply(readModel, Opened(), Deposited(100.50m), Withdrawn(30m));

        var summary = await readModel.GetAsync(_account, Token);
        Assert.NotNull(summary);
        Assert.Equal(Money.Of(70.50m, Currency.Eur), summary.Balance);
        Assert.Equal(3, summary.Version);
        Assert.Equal(
            [("deposit", 100.50m, 100.50m), ("withdrawal", -30m, 70.50m)],
            await StatementLines());
        Assert.Equal(3, await readModel.GetCheckpointAsync(Token));
    }

    [Fact]
    public async Task Events_the_checkpoint_already_covers_change_nothing()
    {
        var readModel = await NewReadModel();
        await Apply(readModel, Opened(), Deposited(100m));

        // what a crash between commit and the next read looks like: the same events again
        await Apply(readModel, Opened(), Deposited(100m));

        Assert.Equal(Money.Of(100m, Currency.Eur), (await readModel.GetAsync(_account, Token))!.Balance);
        Assert.Single(await StatementLines());
    }

    [Fact]
    public async Task Other_events_only_move_the_checkpoint()
    {
        var readModel = await NewReadModel();

        await Apply(readModel, new SomethingHappened(1, Monday));

        Assert.Equal(1, await readModel.GetCheckpointAsync(Token));
        Assert.Null(await readModel.GetAsync(_account, Token));
    }

    [Fact]
    public async Task A_restarted_runner_picks_up_from_the_checkpoint_in_the_database()
    {
        var connectionString = await fixture.CreateDatabaseAsync(Token);
        var events = new InMemoryEventStore();
        var stream = StreamId.For("account", _account.Value);
        await events.AppendAsync(stream, 0, [Opened(), Deposited(10m)], Token);

        var first = new SqlServerAccountReadModel(connectionString);
        await first.CreateSchemaAsync(Token);
        using (var runner = new ProjectionRunner(events, new InMemoryCheckpointStore(), [first]))
        {
            Assert.Equal(2, await runner.CatchUpAsync(Token));
        }

        await events.AppendAsync(stream, 2, [Deposited(5m)], Token);

        // a fresh in-memory checkpoint store, as after a restart: the database still knows where it was
        var restarted = new SqlServerAccountReadModel(connectionString);
        using var again = new ProjectionRunner(events, new InMemoryCheckpointStore(), [restarted]);
        Assert.Equal(1, await again.CatchUpAsync(Token));
        Assert.Equal(Money.Of(15m, Currency.Eur), (await restarted.GetAsync(_account, Token))!.Balance);
    }

    [Fact]
    public async Task A_rebuild_through_the_runner_ends_with_the_same_balance_lines_and_checkpoint()
    {
        var readModel = await NewReadModel();
        var events = new InMemoryEventStore();
        await events.AppendAsync(
            StreamId.For("account", _account.Value), 0, [Opened(), Deposited(100.50m), Withdrawn(30m)], Token);
        using var runner = new ProjectionRunner(events, new InMemoryCheckpointStore(), [readModel]);
        await runner.CatchUpAsync(Token);
        var lines = await StatementLines();

        Assert.Equal(3, await runner.RebuildAsync(readModel.Name, cancellationToken: Token));

        Assert.Equal(Money.Of(70.50m, Currency.Eur), (await readModel.GetAsync(_account, Token))!.Balance);
        Assert.Equal(lines, await StatementLines());
        Assert.Equal(3, await readModel.GetCheckpointAsync(Token));
    }

    [Fact]
    public async Task A_writer_that_fell_behind_cannot_move_the_checkpoint_back()
    {
        var readModel = await NewReadModel();
        await Apply(readModel, Opened(), Deposited(100m));
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(Token);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(Token);
        await Execute("update dbo.account_balances set version = version", connection, transaction);

        // it reads the checkpoint at 2, then waits for the balance row
        var frozen = new RecordedEvent(StreamId.For("account", _account.Value), 3, 3, new AccountFrozen(_account, FreezeReason.CourtOrder, Monday));
        var behind = readModel.ApplyAsync(frozen, Token);
        await WaitUntilBlockedBy(connection.ServerProcessId);
        await Execute("update dbo.projection_checkpoints set position = 5", connection, transaction);
        await transaction.CommitAsync(Token);

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => behind);
        Assert.Equal(5, await readModel.GetCheckpointAsync(Token));
        Assert.Equal(AccountStatus.Open, (await readModel.GetAsync(_account, Token))!.Status);
    }

    [Fact]
    public async Task Forgetting_drops_the_iban_and_keeps_the_balance()
    {
        var readModel = await NewReadModel();
        await Apply(readModel, Opened(), Deposited(25m));

        await readModel.ForgetAsync(_account, Token);

        var summary = await readModel.GetAsync(_account, Token);
        Assert.NotNull(summary);
        Assert.Null(summary.Iban);
        Assert.Equal(Money.Of(25m, Currency.Eur), summary.Balance);
    }

    [Fact]
    public async Task Creating_the_schema_twice_is_harmless()
    {
        var readModel = await NewReadModel();

        await readModel.CreateSchemaAsync(Token);
    }

    private static async Task Apply(SqlServerAccountReadModel readModel, params IDomainEvent[] events)
    {
        var stream = StreamId.For("account", Guid.CreateVersion7());
        for (var i = 0; i < events.Length; i++)
        {
            var account = AccountOf(events[i]);
            var recorded = new RecordedEvent(
                account is { } id ? StreamId.For("account", id.Value) : stream, i + 1, i + 1, events[i]);
            await readModel.ApplyAsync(recorded, Token);
        }
    }

    private static AccountId? AccountOf(IDomainEvent domainEvent) =>
        AccountSummaryProjection.TryGetAccount(domainEvent, out var id) ? id : null;

    private async Task<IReadOnlyList<(string Kind, decimal Amount, decimal BalanceAfter)>> StatementLines()
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(Token);
        await using var command = new SqlCommand(
            "select kind, amount, balance_after from dbo.statement_lines where account_id = @id order by version",
            connection);
        command.Parameters.AddWithValue("@id", _account.Value);
        await using var reader = await command.ExecuteReaderAsync(Token);
        var lines = new List<(string, decimal, decimal)>();
        while (await reader.ReadAsync(Token))
        {
            lines.Add((reader.GetString(0), reader.GetDecimal(1), reader.GetDecimal(2)));
        }

        return lines;
    }

    private static async Task Execute(string sql, SqlConnection connection, SqlTransaction transaction)
    {
        await using var command = new SqlCommand(sql, connection, transaction);
        await command.ExecuteNonQueryAsync(Token);
    }

    private async Task WaitUntilBlockedBy(int session)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(Token);
        await using var command = new SqlCommand(
            "select count(*) from sys.dm_exec_requests where blocking_session_id = @session", connection);
        command.Parameters.AddWithValue("@session", session);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        while ((int)(await command.ExecuteScalarAsync(timeout.Token))! == 0)
        {
            await Task.Delay(20, timeout.Token);
        }
    }

    private async Task<SqlServerAccountReadModel> NewReadModel()
    {
        _connectionString = await fixture.CreateDatabaseAsync(Token);
        var readModel = new SqlServerAccountReadModel(_connectionString);
        await readModel.CreateSchemaAsync(Token);
        return readModel;
    }

    private AccountOpened Opened() => new(_account, Iban, Currency.Eur, Monday);

    private MoneyDeposited Deposited(decimal amount) => new(_account, Money.Of(amount, Currency.Eur), Monday);

    private MoneyWithdrawn Withdrawn(decimal amount) => new(_account, Money.Of(amount, Currency.Eur), Monday);
}
