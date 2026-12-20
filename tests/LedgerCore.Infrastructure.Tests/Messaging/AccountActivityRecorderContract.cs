using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using LedgerCore.Infrastructure.Messaging.Activity;

namespace LedgerCore.Infrastructure.Tests.Messaging;

// the same tests on both engines: the inbox insert is the part that differs
public abstract class AccountActivityRecorderContract(DbDataSource dataSource, AccountActivityRecorder recorder)
{
    private const string TransferCompleted = "ledger.transfer.completed.v1";

    private static readonly DateTimeOffset At = new(2026, 12, 20, 19, 30, 0, TimeSpan.Zero);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_completed_transfer_writes_a_debit_and_a_credit_line()
    {
        var (source, destination) = (Guid.CreateVersion7(), Guid.CreateVersion7());

        Assert.True(await recorder.RecordAsync(NewMessageId(), TransferCompleted, Transfer(source, destination, 40.25m), Token));

        Assert.Equal([("Debited", 40.25m)], await LinesFor(source));
        Assert.Equal([("Credited", 40.25m)], await LinesFor(destination));
    }

    [Fact]
    public async Task A_redelivered_message_writes_its_lines_once()
    {
        var (source, destination) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        var messageId = NewMessageId();
        var payload = Transfer(source, destination, 10m);

        Assert.True(await recorder.RecordAsync(messageId, TransferCompleted, payload, Token));
        Assert.False(await recorder.RecordAsync(messageId, TransferCompleted, payload, Token));

        Assert.Single(await LinesFor(source));
    }

    [Fact]
    public async Task Two_deliveries_of_one_message_at_the_same_time_write_its_lines_once()
    {
        var (source, destination) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        var messageId = NewMessageId();
        var payload = Transfer(source, destination, 10m);

        var results = await Task.WhenAll(
            Enumerable.Range(0, 4).Select(_ => recorder.RecordAsync(messageId, TransferCompleted, payload, Token)));

        Assert.Single(results, recorded => recorded);
        Assert.Single(await LinesFor(source));
    }

    [Fact]
    public async Task A_message_it_cannot_read_leaves_no_inbox_row_so_a_fixed_copy_still_goes_through()
    {
        var (source, destination) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        var messageId = NewMessageId();

        await Assert.ThrowsAnyAsync<JsonException>(() => recorder.RecordAsync(messageId, TransferCompleted, "null", Token));

        Assert.True(await recorder.RecordAsync(messageId, TransferCompleted, Transfer(source, destination, 5m), Token));
        Assert.Single(await LinesFor(source));
    }

    private static string NewMessageId() => Guid.CreateVersion7().ToString();

    private static string Transfer(Guid source, Guid destination, decimal amount) =>
        $$"""
        {"transferId":"{{Guid.CreateVersion7()}}","sourceAccountId":"{{source}}","destinationAccountId":"{{destination}}",
         "amount":{{amount.ToString(CultureInfo.InvariantCulture)}},"currency":"EUR","occurredAt":"{{At:O}}"}
        """;

    private async Task<List<(string Kind, decimal Amount)>> LinesFor(Guid account)
    {
        await using var command = dataSource.CreateCommand();
        command.CommandText = "select kind, amount from account_activity where account_id = @account_id";
        var parameter = command.CreateParameter();
        parameter.ParameterName = "@account_id";
        parameter.Value = account;
        command.Parameters.Add(parameter);

        var lines = new List<(string, decimal)>();
        await using var reader = await command.ExecuteReaderAsync(Token);
        while (await reader.ReadAsync(Token))
        {
            lines.Add((reader.GetString(0), reader.GetDecimal(1)));
        }

        return lines;
    }
}
