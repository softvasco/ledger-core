using LedgerCore.Domain.Abstractions;
using LedgerCore.Domain.Accounts;
using LedgerCore.Domain.Transfers;
using AccountEvents = LedgerCore.Domain.Accounts.Events;
using AccountsV1 = LedgerCore.Contracts.Accounts.V1;
using TransferEvents = LedgerCore.Domain.Transfers.Events;
using TransfersV1 = LedgerCore.Contracts.Transfers.V1;

namespace LedgerCore.Application.Messaging;

/// <summary>Turns the domain events about to be saved into the events other services consume (ADR 0016).</summary>
public static class IntegrationEvents
{
    public static IReadOnlyCollection<object> For(Account account, IEnumerable<IDomainEvent> pending)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(pending);

        return [.. pending.OfType<AccountEvents.AccountOpened>()
            .Select(e => new AccountsV1.AccountOpened(e.AccountId.Value, e.Currency.Code, e.OccurredAt))];
    }

    // the domain events only carry the transfer id, so the rest comes from the transfer itself
    public static IReadOnlyCollection<object> For(Transfer transfer, IEnumerable<IDomainEvent> pending)
    {
        ArgumentNullException.ThrowIfNull(transfer);
        ArgumentNullException.ThrowIfNull(pending);

        return [.. pending.Select(e => Map(transfer, e)).OfType<object>()];
    }

    private static object? Map(Transfer transfer, IDomainEvent domainEvent) => domainEvent switch
    {
        TransferEvents.TransferCompleted completed => new TransfersV1.TransferCompleted(
            transfer.Id.Value,
            transfer.Source.Value,
            transfer.Destination.Value,
            transfer.Amount.Amount,
            transfer.Amount.Currency.Code,
            completed.OccurredAt),
        TransferEvents.TransferFailed failed =>
            new TransfersV1.TransferFailed(transfer.Id.Value, failed.Reason, failed.OccurredAt),

        // to a consumer a compensated transfer failed too: the money ended up back where it started
        TransferEvents.TransferCompensated compensated =>
            new TransfersV1.TransferFailed(transfer.Id.Value, compensated.Reason, compensated.OccurredAt),
        _ => null,
    };
}
