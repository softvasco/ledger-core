using System.Security.Cryptography;
using LedgerCore.Application.PersonalData;
using Npgsql;

namespace LedgerCore.Infrastructure.PersonalData;

/// <summary>Keys in keys.personal_data_keys, kept apart from the events (ADR-0020).</summary>
public sealed class PostgresPersonalDataKeys : IPersonalDataKeys
{
    private const int KeySizeInBytes = 32;

    private const string Schema =
        """
        create schema if not exists keys;

        create table if not exists keys.personal_data_keys (
            subject_id uuid primary key,
            key_material bytea null,
            created_at timestamptz not null,
            forgotten_at timestamptz null,
            constraint personal_data_keys_key_or_tombstone
                check ((key_material is null) <> (forgotten_at is null))
        );
        """;

    private readonly NpgsqlDataSource _dataSource;
    private readonly TimeProvider _time;

    public PostgresPersonalDataKeys(NpgsqlDataSource dataSource, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        ArgumentNullException.ThrowIfNull(time);

        _dataSource = dataSource;
        _time = time;
    }

    public async Task CreateSchemaAsync(CancellationToken cancellationToken = default)
    {
        await using var command = _dataSource.CreateCommand(Schema);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<byte[]> GetOrCreateAsync(Guid subjectId, CancellationToken cancellationToken = default)
    {
        // separate statements: a select inside the insert can miss a key another caller just committed
        await using var batch = _dataSource.CreateBatch();
        var insert = new NpgsqlBatchCommand(
            """
            insert into keys.personal_data_keys (subject_id, key_material, created_at)
            values (@subject, @key, @now)
            on conflict (subject_id) do nothing
            """);
        insert.Parameters.AddWithValue("subject", subjectId);
        insert.Parameters.AddWithValue("key", RandomNumberGenerator.GetBytes(KeySizeInBytes));
        insert.Parameters.AddWithValue("now", _time.GetUtcNow());
        var select = new NpgsqlBatchCommand("select key_material from keys.personal_data_keys where subject_id = @subject");
        select.Parameters.AddWithValue("subject", subjectId);
        batch.BatchCommands.Add(insert);
        batch.BatchCommands.Add(select);

        return await batch.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as byte[]
            ?? throw PersonalDataForgottenException.For(subjectId);
    }

    public async Task<byte[]?> FindAsync(Guid subjectId, CancellationToken cancellationToken = default)
    {
        await using var command = _dataSource.CreateCommand(
            "select key_material from keys.personal_data_keys where subject_id = @subject");
        command.Parameters.AddWithValue("subject", subjectId);

        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as byte[];
    }

    public async Task DeleteAsync(Guid subjectId, CancellationToken cancellationToken = default)
    {
        // a tombstone, so the subject can't get a fresh key and have new data readable again
        await using var command = _dataSource.CreateCommand(
            """
            insert into keys.personal_data_keys (subject_id, key_material, created_at, forgotten_at)
            values (@subject, null, @now, @now)
            on conflict (subject_id) do update
            set key_material = null,
                forgotten_at = coalesce(personal_data_keys.forgotten_at, excluded.forgotten_at)
            """);
        command.Parameters.AddWithValue("subject", subjectId);
        command.Parameters.AddWithValue("now", _time.GetUtcNow());
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
