using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using LedgerCore.Application.EventStore;
using LedgerCore.Application.Snapshots;
using LedgerCore.Domain.Accounts;
using LedgerCore.Infrastructure.EventStore.Serialization;
using LedgerCore.Infrastructure.PersonalData;
using Npgsql;
using NpgsqlTypes;

namespace LedgerCore.Infrastructure.Snapshots;

/// <summary>Latest snapshot per stream in the snapshots table, next to the events.</summary>
public sealed class PostgresSnapshotStore<TSnapshot> : ISnapshotStore<TSnapshot>
    where TSnapshot : class
{
    private readonly NpgsqlDataSource _dataSource;
    private readonly JsonTypeInfo<TSnapshot> _json;
    private readonly string _document;
    private readonly PersonalDataProtector _personalData;

    /// <summary>Document names the snapshot for <see cref="PersonalDataProtector"/>.</summary>
    public PostgresSnapshotStore(
        NpgsqlDataSource dataSource,
        JsonTypeInfo<TSnapshot> json,
        string document,
        PersonalDataProtector personalData)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        ArgumentNullException.ThrowIfNull(json);
        ArgumentException.ThrowIfNullOrWhiteSpace(document);
        ArgumentNullException.ThrowIfNull(personalData);

        _dataSource = dataSource;
        _json = json;
        _document = document;
        _personalData = personalData;
    }

    public async Task<TSnapshot?> LoadAsync(StreamId stream, CancellationToken cancellationToken = default)
    {
        await using var command = _dataSource.CreateCommand(
            "select data from snapshots where stream_category = @category and stream_id = @id");
        command.Parameters.AddWithValue("category", stream.Category);
        command.Parameters.AddWithValue("id", stream.Id);

        if (await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not string data)
        {
            return null;
        }

        data = await _personalData.UnprotectAsync(stream, _document, data, cancellationToken).ConfigureAwait(false);

        // a snapshot from an older shape is just a cache miss, the events still rebuild the state
        try
        {
            return JsonSerializer.Deserialize(data, _json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public async Task SaveAsync(
        StreamId stream,
        long version,
        TSnapshot snapshot,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(version);
        ArgumentNullException.ThrowIfNull(snapshot);
        var json = await _personalData
            .ProtectAsync(stream, _document, JsonSerializer.Serialize(snapshot, _json), cancellationToken)
            .ConfigureAwait(false);

        await using var command = _dataSource.CreateCommand(
            """
            insert into snapshots (stream_category, stream_id, version, data)
            values (@category, @id, @version, @data)
            on conflict (stream_category, stream_id) do update
            set version = excluded.version, data = excluded.data, taken_at = now()
            where snapshots.version < excluded.version
            """);
        command.Parameters.AddWithValue("category", stream.Category);
        command.Parameters.AddWithValue("id", stream.Id);
        command.Parameters.AddWithValue("version", version);
        command.Parameters.AddWithValue("data", NpgsqlDbType.Jsonb, json);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>Ready-made snapshot stores for the aggregates in this ledger.</summary>
public static class PostgresSnapshotStore
{
    public static PostgresSnapshotStore<AccountSnapshot> ForAccounts(
        NpgsqlDataSource dataSource, PersonalDataProtector personalData) =>
        new(dataSource, LedgerJsonContext.Default.AccountSnapshot, PersonalDataProtector.AccountSnapshot, personalData);
}
