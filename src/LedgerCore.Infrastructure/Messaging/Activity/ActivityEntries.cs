using System.Reflection;
using System.Text.Json;
using LedgerCore.Contracts;
using LedgerCore.Contracts.Accounts.V1;
using LedgerCore.Contracts.Transfers.V1;

namespace LedgerCore.Infrastructure.Messaging.Activity;

/// <summary>Turns an integration event off the wire into the feed lines it adds.</summary>
public static class ActivityEntries
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static readonly string AccountOpenedType = WireType<AccountOpened>();
    private static readonly string TransferCompletedType = WireType<TransferCompleted>();

    public static IReadOnlyList<ActivityEntry> From(string type, string payload)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        ArgumentNullException.ThrowIfNull(payload);

        if (type == AccountOpenedType)
        {
            var opened = Read<AccountOpened>(payload);
            return [new ActivityEntry(opened.AccountId, ActivityKind.Opened, null, opened.Currency, opened.OccurredAt)];
        }

        if (type == TransferCompletedType)
        {
            var transfer = Read<TransferCompleted>(payload);
            return
            [
                new ActivityEntry(transfer.SourceAccountId, ActivityKind.Debited, transfer.Amount, transfer.Currency, transfer.OccurredAt),
                new ActivityEntry(transfer.DestinationAccountId, ActivityKind.Credited, transfer.Amount, transfer.Currency, transfer.OccurredAt),
            ];
        }

        // a failed transfer moved nothing, and an event we don't know yet is someone else's business
        return [];
    }

    private static T Read<T>(string payload) =>
        JsonSerializer.Deserialize<T>(payload, Json)
            ?? throw new JsonException($"The payload for {typeof(T).Name} was null.");

    private static string WireType<T>() => typeof(T).GetCustomAttribute<IntegrationEventAttribute>()!.Type;
}
