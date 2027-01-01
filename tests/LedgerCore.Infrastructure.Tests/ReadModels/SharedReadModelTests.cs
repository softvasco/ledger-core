using LedgerCore.Application.EventStore;
using LedgerCore.Application.Projections;
using LedgerCore.Domain.Accounts;
using LedgerCore.Domain.Accounts.Events;
using LedgerCore.Domain.Monetary;
using LedgerCore.Infrastructure.EventStore;
using LedgerCore.Infrastructure.Projections;
using LedgerCore.Infrastructure.ReadModels;
using LedgerCore.Infrastructure.Tests.EventStore;
using Microsoft.Data.SqlClient;

namespace LedgerCore.Infrastructure.Tests.ReadModels;

// two read models on one database stand in for two API instances
public class SharedReadModelTests(SqlServerFixture fixture) : IClassFixture<SqlServerFixture>
{
    private static readonly DateTimeOffset Monday = new(2026, 12, 28, 9, 0, 0, TimeSpan.Zero);

    private readonly AccountId _account = AccountId.From(Guid.CreateVersion7());
    private readonly InMemoryEventStore _events = new();
    private string _connectionString = "";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Two_instances_catching_up_together_apply_each_event_once()
    {
        const int Deposits = 60;
        var (first, second) = await TwoInstances();
        await Append(Deposits);
        using var one = Runner(first);
        using var two = Runner(second);

        var applied = await Task.WhenAll(CatchUpUntilDone(one, first, Deposits + 1), CatchUpUntilDone(two, second, Deposits + 1));

        Assert.Equal(Deposits + 1, applied.Sum());
        Assert.Equal(Money.Of(Deposits, Currency.Eur), (await first.GetAsync(_account, Token))!.Balance);
    }

    [Fact]
    public async Task While_one_instance_writes_the_other_gets_no_lock()
    {
        var (first, second) = await TwoInstances();

        await using (await first.LockAsync(Token))
        {
            Assert.Null(await second.TryLockAsync(Token));
        }

        await using var held = await second.TryLockAsync(Token);
        Assert.NotNull(held);
    }

    [Fact]
    public async Task An_instance_that_dies_leaves_no_lock_behind()
    {
        var (first, second) = await TwoInstances();
        await using var held = await first.LockAsync(Token);

        await KillTheSessionHoldingTheLock();

        await using var taken = await second.LockAsync(Token);
        Assert.NotNull(taken);
    }

    [Fact]
    public async Task Giving_up_the_wait_for_a_rebuild_leaves_the_lock_where_it_was()
    {
        var (first, second) = await TwoInstances();
        await Append(1);
        using var runner = Runner(second);
        using var giveUp = CancellationTokenSource.CreateLinkedTokenSource(Token);

        await using (await first.LockAsync(Token))
        {
            var rebuild = runner.RebuildAsync(second.Name, cancellationToken: giveUp.Token);
            giveUp.CancelAfter(TimeSpan.FromMilliseconds(200));
            await Assert.ThrowsAnyAsync<Exception>(() => rebuild);
            Assert.Null(await second.TryLockAsync(Token));
        }

        Assert.Equal(2, await runner.RebuildAsync(second.Name, cancellationToken: Token));
    }

    private static async Task<int> CatchUpUntilDone(ProjectionRunner runner, SqlServerAccountReadModel readModel, long end)
    {
        var applied = 0;
        while (await readModel.GetCheckpointAsync(Token) < end)
        {
            applied += await runner.CatchUpAsync(Token);
        }

        return applied;
    }

    private ProjectionRunner Runner(SqlServerAccountReadModel readModel) =>
        new(_events, new InMemoryCheckpointStore(), [readModel]);

    private async Task<(SqlServerAccountReadModel First, SqlServerAccountReadModel Second)> TwoInstances()
    {
        _connectionString = await fixture.CreateDatabaseAsync(Token);
        var first = new SqlServerAccountReadModel(_connectionString);
        await first.CreateSchemaAsync(Token);
        return (first, new SqlServerAccountReadModel(_connectionString));
    }

    private async Task Append(int deposits)
    {
        var opened = new AccountOpened(_account, Iban.Parse("PT50000201231234567890154"), Currency.Eur, Monday);
        var euros = Enumerable.Repeat(new MoneyDeposited(_account, Money.Of(1m, Currency.Eur), Monday), deposits);
        await _events.AppendAsync(StreamId.For("account", _account.Value), 0, [opened, .. euros], Token);
    }

    private async Task KillTheSessionHoldingTheLock()
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(Token);
        await using var command = new SqlCommand(
            """
            declare @kill nvarchar(20) = (
                select concat('kill ', request_session_id) from sys.dm_tran_locks
                where resource_type = 'APPLICATION' and resource_database_id = db_id());
            exec (@kill);
            """,
            connection);
        await command.ExecuteNonQueryAsync(Token);
    }
}
