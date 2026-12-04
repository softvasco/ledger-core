using LedgerCore.Application.EventStore;
using LedgerCore.Infrastructure.EventStore.Postgres;
using LedgerCore.Infrastructure.EventStore.Serialization;
using LedgerCore.Infrastructure.PersonalData;
using LedgerCore.Infrastructure.Tests.EventStore;
using Npgsql;

namespace LedgerCore.Infrastructure.Tests.PersonalData;

public sealed class PostgresPersonalDataInEventsTests(PostgresFixture fixture)
    : PersonalDataInEventsContract, IClassFixture<PostgresFixture>, IAsyncDisposable
{
    private NpgsqlDataSource _dataSource = null!;

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        if (_dataSource is not null)
        {
            await _dataSource.DisposeAsync();
        }
    }

    protected override async Task<IEventStore> CreateStoreAsync(
        JsonEventSerializer serializer, PersonalDataProtector personalData)
    {
        _dataSource = await fixture.CreateDatabaseAsync(Token);
        var store = new PostgresEventStore(_dataSource, serializer, personalData);
        await store.CreateSchemaAsync(Token);
        return store;
    }

    protected override async Task<string> ReadStoredJsonAsync(StreamId stream)
    {
        await using var command = _dataSource.CreateCommand(
            "select data::text from events where stream_id = @id and version = 1");
        command.Parameters.AddWithValue("id", stream.Id);
        return (string)(await command.ExecuteScalarAsync(Token))!;
    }
}
