using System.Diagnostics;
using System.Globalization;
using System.Net;
using Azure.Messaging.ServiceBus;
using LedgerCore.Functions.Webhooks;

namespace LedgerCore.Functions.Tests.Hosting;

public class TransferWebhooksInTheHostTests(FunctionsHost host) : IClassFixture<FunctionsHost>
{
    private const string Completed = """{"transferId":"019b0000-0000-7000-8000-000000000001","amount":12.3400,"currency":"EUR","occurredAt":"2026-12-29T18:00:00+00:00"}""";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_completed_transfer_reaches_the_partner_signed()
    {
        await Publish("delivered", "ledger.transfer.completed.v1", Completed);

        var call = (await Calls("delivered", 1)).Single();
        var sentAt = DateTimeOffset.FromUnixTimeSeconds(long.Parse(call.Timestamp, CultureInfo.InvariantCulture));
        Assert.Equal(new WebhookSignature(host.Secret).Sign("delivered", sentAt, call.Body), call.Signature);
        Assert.Contains(Completed, call.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_account_event_is_filtered_out_before_it_gets_here()
    {
        await Publish("account", "ledger.account.opened.v1", """{"occurredAt":"2026-12-29T18:00:00+00:00"}""");
        await Publish("after-account", "ledger.transfer.completed.v1", Completed);

        await Calls("after-account", 1);
        Assert.Empty(host.Partner.CallsFor("account"));
    }

    [Fact]
    public async Task A_refused_webhook_ends_in_the_dead_letter_queue()
    {
        host.Partner.Answer("refused", 422);
        await Publish("refused", "ledger.transfer.completed.v1", Completed);

        await using var client = new ServiceBusClient(host.BusConnectionString);
        await using var deadLetters = client.CreateReceiver(
            TransferWebhooks.Topic, TransferWebhooks.Subscription, new ServiceBusReceiverOptions { SubQueue = SubQueue.DeadLetter });
        var message = await deadLetters.ReceiveMessageAsync(TimeSpan.FromSeconds(30), Token);

        Assert.NotNull(message);
        Assert.Equal("refused", message.MessageId);
        Assert.Equal("RefusedByReceiver", message.DeadLetterReason);
        Assert.Equal("HTTP 422", message.DeadLetterErrorDescription);
        Assert.Single(host.Partner.CallsFor("refused"));
        await deadLetters.CompleteMessageAsync(message, Token);
    }

    [Fact]
    public async Task While_the_partner_is_down_the_next_try_waits_for_the_lock_to_run_out()
    {
        host.Partner.Answer("down", 503);
        await Publish("down", "ledger.transfer.completed.v1", Completed);
        await Calls("down", 1);
        var firstTry = Stopwatch.StartNew();
        host.Partner.Answer("down", 200);

        var calls = await Calls("down", 2);

        Assert.InRange(firstTry.Elapsed, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(90));
        Assert.Equal(calls[0].Body, calls[1].Body);
    }

    [Fact]
    public async Task A_refused_webhook_can_be_replayed_once_the_partner_accepts_it()
    {
        host.Partner.Answer("replayed", 400);
        await Publish("replayed", "ledger.transfer.completed.v1", Completed);
        await Calls("replayed", 1);
        host.Partner.Answer("replayed", 200);

        using var http = new HttpClient { BaseAddress = host.Address };
        using var anonymous = await http.PostAsync("api/webhooks/replay", null, Token);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        http.DefaultRequestHeaders.Add("x-functions-key", host.FunctionKey);
        using var replay = await http.PostAsync("api/webhooks/replay?max=5", null, Token);

        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(
            """{"delivered":1,"refused":0,"unreadable":0,"receiverUnavailable":false}""",
            await replay.Content.ReadAsStringAsync(Token));
        Assert.Equal(2, host.Partner.CallsFor("replayed").Length);

        using var tooMany = await http.PostAsync("api/webhooks/replay?max=1000", null, Token);
        Assert.Equal(HttpStatusCode.BadRequest, tooMany.StatusCode);
    }

    private async Task Publish(string id, string type, string body)
    {
        await using var client = new ServiceBusClient(host.BusConnectionString);
        await using var sender = client.CreateSender(TransferWebhooks.Topic);
        await sender.SendMessageAsync(new ServiceBusMessage(body) { MessageId = id, Subject = type }, Token);
    }

    private async Task<PartnerEndpoint.Delivery[]> Calls(string id, int count)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Token);
        limit.CancelAfter(TimeSpan.FromSeconds(100));
        while (host.Partner.CallsFor(id).Length < count)
        {
            Assert.False(limit.IsCancellationRequested, $"{count} calls for {id} never came. Host log:\n{await host.LogsAsync()}");
            await Task.Delay(TimeSpan.FromMilliseconds(200), Token);
        }

        return host.Partner.CallsFor(id);
    }
}
