using System.Data;
using System.Security.Cryptography;
using LedgerCore.Application.PersonalData;
using Microsoft.Data.SqlClient;

namespace LedgerCore.Infrastructure.PersonalData;

/// <summary>Keys in keys.personal_data_keys, kept apart from the events (ADR-0020).</summary>
public sealed class SqlServerPersonalDataKeys : IPersonalDataKeys
{
    private const int KeySizeInBytes = 32;

    private const string Schema =
        """
        if schema_id(N'keys') is null
            exec(N'create schema keys');

        if object_id(N'keys.personal_data_keys', N'U') is null
        create table keys.personal_data_keys (
            subject_id uniqueidentifier not null constraint personal_data_keys_pk primary key,
            key_material varbinary(32) null,
            created_at datetimeoffset not null,
            forgotten_at datetimeoffset null,
            constraint personal_data_keys_key_or_tombstone check (
                (key_material is not null and forgotten_at is null)
                or (key_material is null and forgotten_at is not null))
        );
        """;

    // the range lock makes two first calls for one subject agree on a single key
    private const string GetOrCreate =
        """
        set xact_abort on;
        begin transaction;

        insert into keys.personal_data_keys (subject_id, key_material, created_at)
        select @subject, @key, @now
        where not exists (
            select 1 from keys.personal_data_keys with (updlock, serializable) where subject_id = @subject);

        select key_material from keys.personal_data_keys where subject_id = @subject;

        commit transaction;
        """;

    // a tombstone, so the subject can't get a fresh key and have new data readable again
    private const string Forget =
        """
        set xact_abort on;
        begin transaction;

        update keys.personal_data_keys with (updlock, serializable)
        set key_material = null, forgotten_at = coalesce(forgotten_at, @now)
        where subject_id = @subject;

        if @@rowcount = 0
            insert into keys.personal_data_keys (subject_id, key_material, created_at, forgotten_at)
            values (@subject, null, @now, @now);

        commit transaction;
        """;

    private readonly string _connectionString;
    private readonly TimeProvider _time;

    public SqlServerPersonalDataKeys(string connectionString, TimeProvider time)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        ArgumentNullException.ThrowIfNull(time);

        _connectionString = connectionString;
        _time = time;
    }

    public async Task CreateSchemaAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new SqlCommand(Schema, connection);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<byte[]> GetOrCreateAsync(Guid subjectId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new SqlCommand(GetOrCreate, connection);
        AddSubject(command.Parameters, subjectId);
        command.Parameters.Add("@key", SqlDbType.VarBinary, KeySizeInBytes).Value =
            RandomNumberGenerator.GetBytes(KeySizeInBytes);
        command.Parameters.Add("@now", SqlDbType.DateTimeOffset).Value = _time.GetUtcNow();

        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as byte[]
            ?? throw PersonalDataForgottenException.For(subjectId);
    }

    public async Task<byte[]?> FindAsync(Guid subjectId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new SqlCommand(
            "select key_material from keys.personal_data_keys where subject_id = @subject",
            connection);
        AddSubject(command.Parameters, subjectId);

        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as byte[];
    }

    public async Task DeleteAsync(Guid subjectId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new SqlCommand(Forget, connection);
        AddSubject(command.Parameters, subjectId);
        command.Parameters.Add("@now", SqlDbType.DateTimeOffset).Value = _time.GetUtcNow();
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static void AddSubject(SqlParameterCollection parameters, Guid subjectId) =>
        parameters.Add("@subject", SqlDbType.UniqueIdentifier).Value = subjectId;

    private async Task<SqlConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new SqlConnection(_connectionString);
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }
}
