using LedgerCore.Application.Messaging;
using LedgerCore.Domain.Accounts;
using LedgerCore.Domain.Monetary;
using LedgerCore.Domain.Transfers;
using Microsoft.Extensions.Time.Testing;
using AccountsV1 = LedgerCore.Contracts.Accounts.V1;
using TransfersV1 = LedgerCore.Contracts.Transfers.V1;

namespace LedgerCore.Application.Tests.Messaging;

public sealed class IntegrationEventsTests
{
    private static readonly Iban SomeIban = Iban.Parse("PT50 0002 0123 1234 5678 9015 4");

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 18, 20, 0, 0, TimeSpan.Zero));

    [Fact]
    public void An_opened_account_is_published_without_its_iban()
    {
        var account = Account.Open(AccountId.New(_clock), SomeIban, Currency.Eur, _clock);

        var published = IntegrationEvents.For(account, account.PendingEvents);

        Assert.Equal([new AccountsV1.AccountOpened(account.Id.Value, "EUR", _clock.GetUtcNow())], published);
    }

    [Fact]
    public void Deposits_stay_inside_the_ledger()
    {
        var account = Account.Open(AccountId.New(_clock), SomeIban, Currency.Eur, _clock);
        account.MarkCommitted();
        account.Deposit(Money.Of(10m, Currency.Eur), _clock);

        Assert.Empty(IntegrationEvents.For(account, account.PendingEvents));
    }

    [Fact]
    public void A_completed_transfer_tells_consumers_who_paid_whom_and_how_much()
    {
        var transfer = RequestTransfer(12.50m);
        transfer.SourceDebited(_clock);
        transfer.MarkCommitted();
        transfer.Complete(_clock);

        var published = IntegrationEvents.For(transfer, transfer.PendingEvents);

        var expected = new TransfersV1.TransferCompleted(
            transfer.Id.Value, transfer.Source.Value, transfer.Destination.Value, 12.50m, "EUR", _clock.GetUtcNow());
        Assert.Equal([expected], published);
    }

    [Fact]
    public void A_refused_debit_is_published_as_a_failed_transfer()
    {
        var transfer = RequestTransfer(5m);
        transfer.MarkCommitted();
        transfer.Fail("insufficient_funds", _clock);

        var published = IntegrationEvents.For(transfer, transfer.PendingEvents);

        Assert.Equal([new TransfersV1.TransferFailed(transfer.Id.Value, "insufficient_funds", _clock.GetUtcNow())], published);
    }

    [Fact]
    public void A_compensated_transfer_is_published_as_a_failed_one()
    {
        var transfer = RequestTransfer(5m);
        transfer.SourceDebited(_clock);
        transfer.MarkCommitted();
        transfer.Compensate("account_closed", _clock);

        var published = IntegrationEvents.For(transfer, transfer.PendingEvents);

        Assert.Equal([new TransfersV1.TransferFailed(transfer.Id.Value, "account_closed", _clock.GetUtcNow())], published);
    }

    [Fact]
    public void Steps_in_the_middle_of_a_transfer_are_not_published()
    {
        var transfer = RequestTransfer(5m);
        transfer.SourceDebited(_clock);

        Assert.Empty(IntegrationEvents.For(transfer, transfer.PendingEvents));
    }

    private Transfer RequestTransfer(decimal amount) => Transfer.Request(
        TransferId.New(_clock), AccountId.New(_clock), AccountId.New(_clock), Money.Of(amount, Currency.Eur), _clock);
}
