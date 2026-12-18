using LedgerCore.Application.EventStore;
using LedgerCore.Infrastructure.EventStore.SqlServer;
using Microsoft.Data.SqlClient;
using LedgerCore.Infrastructure.PersonalData;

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
