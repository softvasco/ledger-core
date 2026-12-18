using System.Buffers;
using System.Data;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using LedgerCore.Application.EventStore;
using LedgerCore.Domain.Abstractions;
using LedgerCore.Infrastructure.PersonalData;
using Microsoft.Data.SqlClient;
using OutboxKit;

namespace LedgerCore.Infrastructure.EventStore.SqlServer;

/// <summary>Event store on one SQL Server table; see <see cref="CreateSchemaAsync"/>.</summary>
public sealed class SqlServerEventStore : IEventStore
{
    internal const string AppendLockResource = "ledger-core/events/append";

    private const string StreamVersionKey = "events_stream_version_key";
    private const int UniqueConstraintViolation = 2627;
    private const int AppendLockRefused = 51000;

    // one round trip, so the append lock is never held while a packet crosses the network
    private const string AppendBatchTemplate =
        """
        set nocount on;
        set xact_abort on;
        begin transaction;

        -- IDENTITY hands out positions at insert, not at commit, so appends go one at a time
        declare @lock int;
        exec @lock = sp_getapplock @Resource = @resource, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = -1;
        if @lock < 0
            throw 51000, 'sp_getapplock refused the append lock.', 1;

        declare @actual bigint =
            (select isnull(max(version), 0) from dbo.events where stream_category = @category and stream_id = @id);
        if @actual <> @expected
        begin
            rollback transaction;
            select @actual;
            return;
        end

        -- only insert ... select ... order by promises identity values in that order
        insert into dbo.events (stream_category, stream_id, version, event_type, data)
        select @category, @id, version, event_type, data
        from openjson(@events) with (version bigint, event_type nvarchar(200) '$.type', data nvarchar(max))
        order by version;

        insert into {outbox} (id, type, payload, created_at, ordering_key, trace_parent)
        select id, type, payload, created_at, ordering_key, trace_parent
        from openjson(@messages) with (
            id uniqueidentifier, type nvarchar(256), payload nvarchar(max), created_at datetimeoffset,
            ordering_key nvarchar(256), trace_parent varchar(55));

        commit transaction;
        select @actual;
        """;

    private readonly string _connectionString;
    private readonly IEventSerializer _serializer;
    private readonly PersonalDataProtector _personalData;
    private readonly OutboxMessageFactory? _outbox;
    private readonly string _appendBatch;

    /// <summary>Without an <paramref name="outbox"/>, appends that carry messages are refused.</summary>
    public SqlServerEventStore(
        string connectionString,
        IEventSerializer serializer,
        PersonalDataProtector personalData,
        OutboxMessageFactory? outbox = null,
        OutboxTable? outboxTable = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        ArgumentNullException.ThrowIfNull(serializer);
        ArgumentNullException.ThrowIfNull(personalData);

        _connectionString = connectionString;
        _serializer = serializer;
        _personalData = personalData;
        _outbox = outbox;
        _appendBatch = AppendBatchTemplate.Replace("{outbox}", (outboxTable ?? new OutboxTable()).Name, StringComparison.Ordinal);
    }

    public async Task CreateSchemaAsync(CancellationToken cancellationToken = default)
    {
        var schema = await ReadSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new SqlCommand(schema, connection);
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

        var outgoing = ToOutboxMessages(stream, messages);

        var serialized = new SerializedEvent[events.Count];
        var index = 0;
        foreach (var @event in events)
        {
            serialized[index++] = await _personalData
                .ProtectAsync(stream, _serializer.Serialize(@event), cancellationToken)
                .ConfigureAwait(false);
        }

        var version = expectedVersion + serialized.Length;
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new SqlCommand(_appendBatch, connection);
        command.Parameters.Add("@resource", SqlDbType.NVarChar, 255).Value = AppendLockResource;
        AddStream(command.Parameters, stream);
        command.Parameters.Add("@expected", SqlDbType.BigInt).Value = expectedVersion;
        command.Parameters.Add("@events", SqlDbType.NVarChar, -1).Value = ToJson(serialized, expectedVersion);
        command.Parameters.Add("@messages", SqlDbType.NVarChar, -1).Value = ToJson(outgoing);

        long actualVersion;
        try
        {
            actualVersion = (long)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
        }
        catch (SqlException e) when (e.Number == AppendLockRefused)
        {
            throw new InvalidOperationException("sp_getapplock refused the append lock.", e);
        }
        catch (SqlException e)
            when (e.Number == UniqueConstraintViolation && e.Message.Contains(StreamVersionKey, StringComparison.Ordinal))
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

        return ReadAsync(
            """
            select stream_category, stream_id, version, position, event_type, data
            from dbo.events
            where stream_category = @category and stream_id = @id and version > @after
            order by version
            """,
            parameters =>
            {
                AddStream(parameters, stream);
                parameters.Add("@after", SqlDbType.BigInt).Value = afterVersion;
            },
            cancellationToken);
    }

    public IAsyncEnumerable<RecordedEvent> ReadAllAsync(
        long afterPosition = 0,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(afterPosition);

        return ReadAsync(
            """
            select stream_category, stream_id, version, position, event_type, data
            from dbo.events
            where position > @after
            order by position
            """,
            parameters => parameters.Add("@after", SqlDbType.BigInt).Value = afterPosition,
            cancellationToken);
    }

    private OutboxMessage[] ToOutboxMessages(StreamId stream, IReadOnlyCollection<object> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        if (messages.Any(m => m is null))
        {
            throw new ArgumentException("Messages can't contain nulls.", nameof(messages));
        }

        if (messages.Count == 0)
        {
            return [];
        }

        var outbox = _outbox ?? throw new InvalidOperationException(
            "This event store has no outbox, so it can't save messages. Pass an OutboxMessageFactory.");

        // the stream is the ordering key, so a consumer sees one transfer's events in the order they happened
        return [.. messages.Select(m => outbox.Create(m, stream.ToString()))];
    }

    private static void RequireStream(StreamId stream)
    {
        if (stream == default)
        {
            throw new ArgumentException("A stream id is required.", nameof(stream));
        }
    }

    private static void AddStream(SqlParameterCollection parameters, StreamId stream)
    {
        parameters.Add("@category", SqlDbType.NVarChar, 100).Value = stream.Category;
        parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = stream.Id;
    }

    private static async Task<long> CurrentVersionAsync(
        SqlConnection connection,
        StreamId stream,
        CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            "select isnull(max(version), 0) from dbo.events where stream_category = @category and stream_id = @id",
            connection);
        AddStream(command.Parameters, stream);
        return (long)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
    }

    private static string ToJson(SerializedEvent[] events, long versionBefore)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartArray();
            for (var i = 0; i < events.Length; i++)
            {
                writer.WriteStartObject();
                writer.WriteNumber("version", versionBefore + i + 1);
                writer.WriteString("type", events[i].EventType);
                writer.WriteString("data", events[i].Json);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static string ToJson(OutboxMessage[] messages)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartArray();
            foreach (var message in messages)
            {
                writer.WriteStartObject();
                writer.WriteString("id", message.Id);
                writer.WriteString("type", message.Type);
                writer.WriteString("payload", message.Payload);
                writer.WriteString("created_at", message.CreatedAt);
                writer.WriteString("ordering_key", message.OrderingKey);
                writer.WriteString("trace_parent", message.TraceParent);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static async Task<string> ReadSchemaAsync(CancellationToken cancellationToken)
    {
        var resource = typeof(SqlServerEventStore).Assembly
            .GetManifestResourceStream(typeof(SqlServerEventStore), "schema.sql")
            ?? throw new InvalidOperationException("schema.sql is missing from the assembly.");
        using var reader = new StreamReader(resource);
        return await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
    }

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

    private async IAsyncEnumerable<RecordedEvent> ReadAsync(
        string sql,
        Action<SqlParameterCollection> addParameters,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var command = new SqlCommand(sql, connection);
            await using (command.ConfigureAwait(false))
            {
                addParameters(command.Parameters);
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
}
