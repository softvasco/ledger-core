using System.Text.Json;
using LedgerCore.Infrastructure.Messaging.Activity;

namespace LedgerCore.Infrastructure.Tests.Messaging;

public class ActivityEntriesTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 20, 19, 30, 0, TimeSpan.Zero);

    [Fact]
    public void An_opened_account_adds_one_line_without_an_amount()
    {
        var account = Guid.CreateVersion7();

        var entries = ActivityEntries.From(
            "ledger.account.opened.v1", $$"""{"accountId":"{{account}}","currency":"EUR","occurredAt":"{{At:O}}"}""");

        Assert.Equal([new ActivityEntry(account, ActivityKind.Opened, null, "EUR", At)], entries);
    }

    [Fact]
    public void A_completed_transfer_debits_the_source_and_credits_the_destination()
    {
        var (source, destination) = (Guid.CreateVersion7(), Guid.CreateVersion7());

        var entries = ActivityEntries.From(
            "ledger.transfer.completed.v1",
            $$"""
            {"transferId":"{{Guid.CreateVersion7()}}","sourceAccountId":"{{source}}","destinationAccountId":"{{destination}}",
             "amount":12.50,"currency":"EUR","occurredAt":"{{At:O}}"}
            """);

        Assert.Equal(
            [
                new ActivityEntry(source, ActivityKind.Debited, 12.50m, "EUR", At),
                new ActivityEntry(destination, ActivityKind.Credited, 12.50m, "EUR", At),
            ],
            entries);
    }

    [Theory]
    [InlineData("ledger.transfer.failed.v1")]
    [InlineData("ledger.account.renamed.v1")]
    public void Events_that_move_no_money_on_an_account_add_nothing(string type)
    {
        Assert.Empty(ActivityEntries.From(type, """{"transferId":"x"}"""));
    }

    [Fact]
    public void A_payload_that_is_not_the_contract_fails_instead_of_writing_a_blank_line()
    {
        Assert.ThrowsAny<JsonException>(() => ActivityEntries.From("ledger.account.opened.v1", "null"));
    }
}
