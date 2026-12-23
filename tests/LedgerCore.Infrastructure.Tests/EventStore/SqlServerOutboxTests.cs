using LedgerCore.Application.EventStore;
using LedgerCore.Infrastructure.EventStore.SqlServer;
using LedgerCore.Infrastructure.PersonalData;
using Microsoft.Data.SqlClient;
using OutboxKit;
using OutboxKit.Stores;

namespace LedgerCore.Infrastructure.Tests.EventStore;

public sealed class SqlServerOutboxTests(SqlServerFixture fixture) : IClassFixture<SqlServerFixture>
{
    private readonly SqlServerEventStore _store = new(
        fixture.ConnectionString,
        new SomethingHappenedSerializer(),
        new PersonalDataProtector(new InMemoryPersonalDataKeys()),
        TestOutbox.Factory());

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Messages_are_saved_with_the_events_under_their_stream_as_ordering_key()
    {
        var stream = NewStream();

        await _store.AppendAsync(stream, 0, [Happened(1)], [new ThingShipped(1), new ThingShipped(2)], Token);

        var saved = await OutboxRowsFor(stream);
        Assert.Equal(2, saved.Count);
        Assert.All(saved, row => Assert.Equal(TestOutbox.ThingShippedType, row.Type));
        Assert.Equal(["{\"number\":1}", "{\"number\":2}"], saved.Select(row => row.Payload).Order());
    }

    [Fact]
    public async Task A_conflicting_append_saves_no_message()
    {
        var stream = NewStream();
        await _store.AppendAsync(stream, 0, [Happened(1)], Token);

        await Assert.ThrowsAsync<ConcurrencyConflictException>(
            () => _store.AppendAsync(stream, 0, [Happened(2)], [new ThingShipped(2)], Token));

        Assert.Empty(await OutboxRowsFor(stream));
    }

    [Fact]
    public async Task A_store_without_an_outbox_refuses_messages_before_writing_anything()
    {
        var stream = NewStream();

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => fixture.Store.AppendAsync(stream, 0, [Happened(1)], [new ThingShipped(1)], Token));

        Assert.Empty(await fixture.Store.ReadStreamAsync(stream, 0, Token).ToListAsync(Token));
    }

    [Fact]
    public async Task Cleanup_leaves_a_sent_row_that_is_locked_for_the_next_run_instead_of_waiting()
    {
        var held = NewStream();
        var free = NewStream();
        await _store.AppendAsync(held, 0, [Happened(1)], [new ThingShipped(1)], Token);
        await _store.AppendAsync(free, 0, [Happened(1)], [new ThingShipped(1)], Token);
        await using var connection = new SqlConnection(fixture.ConnectionString);
        await connection.OpenAsync(Token);
        await ExecuteAsync(connection, null, "update dbo.outbox_messages set dispatched_at = @sent where ordering_key in (@held, @free)");

        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(Token);
        await ExecuteAsync(connection, transaction, "update dbo.outbox_messages set payload = payload where ordering_key = @held");
        var outbox = new SqlServerOutboxStore(
            SqlClientFactory.Instance.CreateDataSource(fixture.ConnectionString + ";Command Timeout=5"), new OutboxTable());
        await outbox.DeleteDispatchedAsync(TestOutbox.Now.AddDays(1), 1000, Token);
        await transaction.RollbackAsync(Token);

        Assert.Single(await OutboxRowsFor(held));
        Assert.Empty(await OutboxRowsFor(free));

        async Task ExecuteAsync(SqlConnection on, SqlTransaction? within, string sql)
        {
            await using var command = new SqlCommand(sql, on, within);
            command.Parameters.AddWithValue("@sent", TestOutbox.Now);
            command.Parameters.AddWithValue("@held", held.ToString());
            command.Parameters.AddWithValue("@free", free.ToString());
            await command.ExecuteNonQueryAsync(Token);
        }
    }

    private static StreamId NewStream() => StreamId.For("test", Guid.CreateVersion7());

    private static SomethingHappened Happened(int number) => new(number, TestOutbox.Now);

    private async Task<List<(string Type, string Payload)>> OutboxRowsFor(StreamId stream)
    {
        await using var connection = new SqlConnection(fixture.ConnectionString);
        await connection.OpenAsync(Token);
        await using var command = new SqlCommand(
            "select type, payload from dbo.outbox_messages where ordering_key = @key", connection);
        command.Parameters.AddWithValue("@key", stream.ToString());
        await using var reader = await command.ExecuteReaderAsync(Token);
        var rows = new List<(string, string)>();
        while (await reader.ReadAsync(Token))
        {
            rows.Add((reader.GetString(0), reader.GetString(1)));
        }

        return rows;
    }
}
