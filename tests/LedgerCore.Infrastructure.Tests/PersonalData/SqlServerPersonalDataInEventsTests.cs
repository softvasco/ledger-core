using LedgerCore.Application.EventStore;
using LedgerCore.Infrastructure.EventStore.Serialization;
using LedgerCore.Infrastructure.EventStore.SqlServer;
using LedgerCore.Infrastructure.PersonalData;
using LedgerCore.Infrastructure.Tests.EventStore;
using Microsoft.Data.SqlClient;

namespace LedgerCore.Infrastructure.Tests.PersonalData;

public sealed class SqlServerPersonalDataInEventsTests(SqlServerFixture fixture)
    : PersonalDataInEventsContract, IClassFixture<SqlServerFixture>
{
    private string _connectionString = null!;

    protected override async Task<IEventStore> CreateStoreAsync(
        JsonEventSerializer serializer, PersonalDataProtector personalData)
    {
        _connectionString = await fixture.CreateDatabaseAsync(Token);
        var store = new SqlServerEventStore(_connectionString, serializer, personalData);
        await store.CreateSchemaAsync(Token);
        return store;
    }

    protected override async Task<string> ReadStoredJsonAsync(StreamId stream)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(Token);
        await using var command = new SqlCommand(
            "select data from dbo.events where stream_id = @id and version = 1", connection);
        command.Parameters.AddWithValue("@id", stream.Id);
        return (string)(await command.ExecuteScalarAsync(Token))!;
    }
}
