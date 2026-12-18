using System.Runtime.CompilerServices;
using LedgerCore.Application.EventStore;
using LedgerCore.Domain.Abstractions;
using LedgerCore.Infrastructure.PersonalData;
using Npgsql;

namespace LedgerCore.Infrastructure.EventStore.Postgres;

/// <summary>Event store on a single PostgreSQL table, created by <see cref="CreateSchemaAsync"/>.</summary>
public sealed class PostgresEventStore : IEventStore
{
    // any constant works, it only has to be the same for every writer
    internal const long AppendLockKey = 0x4C65646765;

    private const string StreamVersionKey = "events_stream_version_key";

    // checked once for the whole append, and order by hands out positions in version order
    private const string InsertEvents =
        """
        insert into events (stream_category, stream_id, version, event_type, data)
        select @category, @id, @expected + e.n, e.event_type, e.data::jsonb
        from unnest(@types, @data) with ordinality as e(event_type, data, n)
        where (select coalesce(max(version), 0) from events
               where stream_category = @category and stream_id = @id) = @expected
        order by e.n
        returning version
        """;

    private readonly NpgsqlDataSource _dataSource;
    private readonly IEventSerializer _serializer;
    private readonly PersonalDataProtector _personalData;

    public PostgresEventStore(NpgsqlDataSource dataSource, IEventSerializer serializer, PersonalDataProtector personalData)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        ArgumentNullException.ThrowIfNull(serializer);
        ArgumentNullException.ThrowIfNull(personalData);

        _dataSource = dataSource;
        _serializer = serializer;
        _personalData = personalData;
    }

    public async Task CreateSchemaAsync(CancellationToken cancellationToken = default)
    {
        var schema = await ReadSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var command = _dataSource.CreateCommand(schema);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public Task<long> AppendAsync(
        StreamId stream,
        long expectedVersion,
        IReadOnlyCollection<IDomainEvent> events,
        CancellationToken cancellationToken = default) =>
        AppendAsync(stream, expectedVersion, events, [], cancellationToken);

    public async Task<long> AppendAsync(
        StreamId stream,
        long expectedVersion,
        IReadOnlyCollection<IDomainEvent> events,
        IReadOnlyCollection<object> messages,
        CancellationToken cancellationToken = default)
    {
        RequireStream(stream);
        ArgumentOutOfRangeException.ThrowIfNegative(expectedVersion);
        ArgumentNullException.ThrowIfNull(events);
        if (events.Count == 0 || events.Any(e => e is null))
        {
            throw new ArgumentException("Append needs at least one event and no nulls.", nameof(events));
        }

        ArgumentNullException.ThrowIfNull(messages);
        if (messages.Count > 0)
        {
            throw new NotSupportedException("This store has no outbox yet.");
        }

        var serialized = new SerializedEvent[events.Count];
        var index = 0;
        foreach (var @event in events)
        {
            serialized[index++] = await _personalData
                .ProtectAsync(stream, _serializer.Serialize(@event), cancellationToken)
                .ConfigureAwait(false);
        }

        await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        // one batch is one implicit transaction in one round trip, so the lock never waits on the network
        await using var batch = new NpgsqlBatch(connection);
        var lockCommand = new NpgsqlBatchCommand("select pg_advisory_xact_lock(@key)");
        lockCommand.Parameters.AddWithValue("key", AppendLockKey);
        batch.BatchCommands.Add(lockCommand);
        batch.BatchCommands.Add(StreamCommand(
            "select coalesce(max(version), 0) from events where stream_category = @category and stream_id = @id",
            stream));
        batch.BatchCommands.Add(AppendCommand(stream, expectedVersion, serialized));
        var version = expectedVersion + serialized.Length;

        long actualVersion;
        try
        {
            await using var reader = await batch.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            await reader.NextResultAsync(cancellationToken).ConfigureAwait(false);
            await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
            actualVersion = reader.GetInt64(0);

            // read to the end so an insert's error surfaces here and not at dispose
            while (await reader.NextResultAsync(cancellationToken).ConfigureAwait(false))
            {
            }
        }
        catch (PostgresException e)
            when (e is { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: StreamVersionKey })
        {
            // only reachable when something wrote to the stream without taking the append lock
            var current = await CurrentVersionAsync(connection, stream, cancellationToken).ConfigureAwait(false);
            throw new ConcurrencyConflictException(stream, expectedVersion, current);
        }

        if (actualVersion != expectedVersion)
        {
            throw new ConcurrencyConflictException(stream, expectedVersion, actualVersion);
        }

        return version;
    }

    public IAsyncEnumerable<RecordedEvent> ReadStreamAsync(
        StreamId stream,
        long afterVersion = 0,
        CancellationToken cancellationToken = default)
    {
        RequireStream(stream);
        ArgumentOutOfRangeException.ThrowIfNegative(afterVersion);

        var command = _dataSource.CreateCommand(
            """
            select stream_category, stream_id, version, position, event_type, data
            from events
            where stream_category = @category and stream_id = @id and version > @after
            order by version
            """);
        command.Parameters.AddWithValue("category", stream.Category);
        command.Parameters.AddWithValue("id", stream.Id);
        command.Parameters.AddWithValue("after", afterVersion);
        return ReadAsync(command, cancellationToken);
    }

    public IAsyncEnumerable<RecordedEvent> ReadAllAsync(
        long afterPosition = 0,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(afterPosition);

        var command = _dataSource.CreateCommand(
            """
            select stream_category, stream_id, version, position, event_type, data
            from events
            where position > @after
            order by position
            """);
        command.Parameters.AddWithValue("after", afterPosition);
        return ReadAsync(command, cancellationToken);
    }

    private static void RequireStream(StreamId stream)
    {
        if (stream == default)
        {
            throw new ArgumentException("A stream id is required.", nameof(stream));
        }
    }

    private static async Task<long> CurrentVersionAsync(
        NpgsqlConnection connection,
        StreamId stream,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            "select coalesce(max(version), 0) from events where stream_category = @category and stream_id = @id",
            connection);
        command.Parameters.AddWithValue("category", stream.Category);
        command.Parameters.AddWithValue("id", stream.Id);
        return (long)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
    }

    private static NpgsqlBatchCommand StreamCommand(string sql, StreamId stream)
    {
        var command = new NpgsqlBatchCommand(sql);
        command.Parameters.AddWithValue("category", stream.Category);
        command.Parameters.AddWithValue("id", stream.Id);
        return command;
    }

    private static NpgsqlBatchCommand AppendCommand(StreamId stream, long expectedVersion, SerializedEvent[] events)
    {
        var command = StreamCommand(InsertEvents, stream);
        command.Parameters.AddWithValue("expected", expectedVersion);
        command.Parameters.AddWithValue("types", events.Select(e => e.EventType).ToArray());
        command.Parameters.AddWithValue("data", events.Select(e => e.Json).ToArray());
        return command;
    }

    private static async Task<string> ReadSchemaAsync(CancellationToken cancellationToken)
    {
        var resource = typeof(PostgresEventStore).Assembly
            .GetManifestResourceStream(typeof(PostgresEventStore), "schema.sql")
            ?? throw new InvalidOperationException("schema.sql is missing from the assembly.");
        using var reader = new StreamReader(resource);
        return await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
    }

    private async IAsyncEnumerable<RecordedEvent> ReadAsync(
        NpgsqlCommand command,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using (command.ConfigureAwait(false))
        {
            var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    var stream = StreamId.For(reader.GetString(0), reader.GetGuid(1));
                    var eventType = reader.GetString(4);
                    var json = await _personalData
                        .UnprotectAsync(stream, eventType, reader.GetString(5), cancellationToken)
                        .ConfigureAwait(false);
                    yield return new RecordedEvent(
                        stream, reader.GetInt64(2), reader.GetInt64(3), _serializer.Deserialize(eventType, json));
                }
            }
        }
    }
}
