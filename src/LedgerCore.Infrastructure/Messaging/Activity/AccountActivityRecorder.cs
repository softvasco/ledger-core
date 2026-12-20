using System.Data;
using System.Data.Common;
using OutboxKit.Inbox;

namespace LedgerCore.Infrastructure.Messaging.Activity;

/// <summary>Writes a message's feed lines and its inbox row in one transaction, so a redelivery writes nothing.</summary>
public sealed class AccountActivityRecorder(DbDataSource dataSource, IInbox inbox)
{
    public const string Consumer = "account-activity";

    private const string Insert =
        """
        insert into account_activity (account_id, message_id, kind, amount, currency, occurred_at)
        values (@account_id, @message_id, @kind, @amount, @currency, @occurred_at)
        """;

    /// <summary>Returns false when the message was already recorded.</summary>
    public async Task<bool> RecordAsync(string messageId, string type, string payload, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(messageId);

        // read the payload first, so a message we can't parse fails before it takes a connection
        var entries = ActivityEntries.From(type, payload);

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        var recorded = await inbox.HandleOnceAsync(
            messageId,
            Consumer,
            transaction,
            (current, token) => InsertAsync(current, messageId, entries, token),
            cancellationToken).ConfigureAwait(false);

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return recorded;
    }

    private static async Task InsertAsync(
        DbTransaction transaction, string messageId, IReadOnlyList<ActivityEntry> entries, CancellationToken cancellationToken)
    {
        foreach (var entry in entries)
        {
            await using var command = transaction.Connection!.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = Insert;
            Add(command, "@account_id", DbType.Guid, entry.AccountId);
            Add(command, "@message_id", DbType.String, messageId);
            Add(command, "@kind", DbType.String, entry.Kind.ToString());
            Add(command, "@amount", DbType.Decimal, entry.Amount);
            Add(command, "@currency", DbType.String, entry.Currency);
            Add(command, "@occurred_at", DbType.DateTimeOffset, entry.OccurredAt.ToUniversalTime());
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static void Add(DbCommand command, string name, DbType type, object? value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.DbType = type;
        parameter.Value = value ?? DBNull.Value;
        command.Parameters.Add(parameter);
    }
}
