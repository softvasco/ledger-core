using System.Net.Http.Json;
using Azure.Messaging.ServiceBus;
using LedgerCore.Api.Accounts;
using Microsoft.AspNetCore.Hosting;
using Npgsql;

namespace LedgerCore.Api.Tests.Messaging;

public class ActivityConsumerTests(PostgresContainer database, ServiceBusEmulator emulator)
    : IClassFixture<PostgresContainer>, IClassFixture<ServiceBusEmulator>
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_opened_account_shows_up_in_its_activity_through_the_topic()
    {
        await using var api = new Api(database.ConnectionString, emulator.ConnectionString);
        using var client = api.CreateClient();

        var response = await client.PostAsJsonAsync(
            "/accounts", new OpenAccountRequest("PT50 0002 0123 1234 5678 9015 4", "EUR"), Token);
        var account = (await response.Content.ReadFromJsonAsync<AccountOpenedResponse>(Token))!.Id;

        Assert.Equal(["Opened"], await WaitForLines(account));
    }

    [Fact]
    public async Task The_same_message_delivered_twice_adds_its_lines_once()
    {
        await using var api = new Api(database.ConnectionString, emulator.ConnectionString);
        _ = api.Services;
        var account = Guid.CreateVersion7();
        var messageId = Guid.CreateVersion7().ToString();

        // what a relay does when it dies between the send and marking the row: same id, sent again
        await using var serviceBus = new ServiceBusClient(emulator.ConnectionString);
        await using var sender = serviceBus.CreateSender("ledger.events");
        for (var copy = 0; copy < 2; copy++)
        {
            await sender.SendMessageAsync(
                new ServiceBusMessage($$"""{"accountId":"{{account}}","currency":"EUR","occurredAt":"2026-12-20T19:30:00+00:00"}""")
                {
                    MessageId = messageId,
                    Subject = "ledger.account.opened.v1",
                },
                Token);
        }

        await WaitForLines(account);
        await WaitUntilTheSubscriptionIsEmpty(serviceBus);

        Assert.Equal(["Opened"], await LinesFor(account));

        // without the inbox the second copy would hit the primary key, fail every delivery and end up here
        await using var deadLetters = serviceBus.CreateReceiver(
            "ledger.events", "activity", new ServiceBusReceiverOptions { SubQueue = SubQueue.DeadLetter });
        Assert.Null(await deadLetters.PeekMessageAsync(cancellationToken: Token));
    }

    [Fact]
    public async Task A_message_it_cannot_read_is_dead_lettered_on_its_first_delivery_with_the_reason()
    {
        await using var api = new Api(database.ConnectionString, emulator.ConnectionString);
        _ = api.Services;
        var messageId = Guid.CreateVersion7().ToString();

        await using var serviceBus = new ServiceBusClient(emulator.ConnectionString);
        await using var sender = serviceBus.CreateSender("ledger.events");
        await sender.SendMessageAsync(
            new ServiceBusMessage("not json") { MessageId = messageId, Subject = "ledger.account.opened.v1" }, Token);

        await using var deadLetters = serviceBus.CreateReceiver(
            "ledger.events", "activity", new ServiceBusReceiverOptions { SubQueue = SubQueue.DeadLetter });
        var parked = await deadLetters.ReceiveMessageAsync(Patience, Token);

        Assert.NotNull(parked);
        Assert.Equal(messageId, parked.MessageId);
        Assert.Equal("UnreadablePayload", parked.DeadLetterReason);
        Assert.Equal(1, parked.DeliveryCount);
        await deadLetters.CompleteMessageAsync(parked, Token);
    }

    [Fact]
    public async Task A_handled_message_leaves_the_inbox_after_the_retention_window_and_its_lines_stay()
    {
        await using var api = new Api(database.ConnectionString, emulator.ConnectionString, new()
        {
            ["Inbox:Retention:RetainFor"] = "00:00:01",
            ["Inbox:Retention:Interval"] = "00:00:01",
        });
        _ = api.Services;
        var account = Guid.CreateVersion7();
        var messageId = Guid.CreateVersion7().ToString();

        await using var serviceBus = new ServiceBusClient(emulator.ConnectionString);
        await using var sender = serviceBus.CreateSender("ledger.events");
        await sender.SendMessageAsync(
            new ServiceBusMessage($$"""{"accountId":"{{account}}","currency":"EUR","occurredAt":"2026-12-20T22:30:00+00:00"}""")
            {
                MessageId = messageId,
                Subject = "ledger.account.opened.v1",
            },
            Token);
        await WaitForLines(account);

        var deadline = DateTimeOffset.UtcNow + Patience;
        while (DateTimeOffset.UtcNow < deadline && await InboxHas(messageId))
        {
            await Task.Delay(200, Token);
        }

        Assert.False(await InboxHas(messageId));
        Assert.Equal(["Opened"], await LinesFor(account));
    }

    private async Task<List<string>> WaitForLines(Guid account)
    {
        var deadline = DateTimeOffset.UtcNow + Patience;
        while (DateTimeOffset.UtcNow < deadline)
        {
            var lines = await LinesFor(account);
            if (lines.Count > 0)
            {
                return lines;
            }

            await Task.Delay(200, Token);
        }

        return [];
    }

    // both copies completed means the second one went through the inbox too, not that it's still waiting
    private static async Task WaitUntilTheSubscriptionIsEmpty(ServiceBusClient serviceBus)
    {
        await using var receiver = serviceBus.CreateReceiver("ledger.events", "activity");
        var deadline = DateTimeOffset.UtcNow + Patience;
        while (DateTimeOffset.UtcNow < deadline && await receiver.PeekMessageAsync(cancellationToken: Token) is not null)
        {
            await Task.Delay(200, Token);
        }
    }

    private async Task<bool> InboxHas(string messageId)
    {
        await using var dataSource = NpgsqlDataSource.Create(database.ConnectionString);
        await using var command = dataSource.CreateCommand("select exists (select 1 from inbox_messages where message_id = @id)");
        command.Parameters.AddWithValue("id", messageId);
        return (bool)(await command.ExecuteScalarAsync(Token))!;
    }

    private async Task<List<string>> LinesFor(Guid account)
    {
        await using var dataSource = NpgsqlDataSource.Create(database.ConnectionString);
        await using var command = dataSource.CreateCommand("select kind from account_activity where account_id = @account");
        command.Parameters.AddWithValue("account", account);

        var lines = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(Token);
        while (await reader.ReadAsync(Token))
        {
            lines.Add(reader.GetString(0));
        }

        return lines;
    }

    private sealed class Api(
        string ledgerConnectionString, string serviceBusConnectionString, Dictionary<string, string>? settings = null)
        : LedgerApi
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("ConnectionStrings:Ledger", ledgerConnectionString);
            builder.UseSetting("ConnectionStrings:ServiceBus", serviceBusConnectionString);
            foreach (var (key, value) in settings ?? [])
            {
                builder.UseSetting(key, value);
            }
        }
    }
}
