using System.Net;
using Azure.Messaging.ServiceBus;
using LedgerCore.Functions.Webhooks;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;

namespace LedgerCore.Functions.Tests.Webhooks;

public class TransferWebhooksTests
{
    private const string Failed = """{"transferId":"019b0000-0000-7000-8000-000000000001","reason":"account.frozen","occurredAt":"2026-12-29T18:00:00+00:00"}""";

    private readonly FakeLogger<TransferWebhooks> _log = new();
    private readonly SettledMessages _actions = new();

    [Fact]
    public async Task A_delivered_webhook_completes_the_message()
    {
        var receiver = new StubReceiver(HttpStatusCode.OK);

        await Handle(receiver, Failed);

        Assert.Equal(["completed message-1"], _actions.Settled);
        Assert.Equal("message-1", Assert.Single(receiver.Received).Headers[WebhookSender.IdHeader]);
    }

    [Fact]
    public async Task A_refused_one_goes_to_the_dead_letter_queue_with_the_answer()
    {
        await Handle(new StubReceiver(HttpStatusCode.UnprocessableEntity), Failed);

        Assert.Equal(["dead-lettered message-1: RefusedByReceiver, HTTP 422"], _actions.Settled);
        Assert.Equal(LogLevel.Error, _log.LatestRecord.Level);
    }

    [Fact]
    public async Task While_the_receiver_is_down_the_message_is_left_locked_to_come_back_later()
    {
        await Handle(new StubReceiver(HttpStatusCode.ServiceUnavailable), Failed);

        Assert.Empty(_actions.Settled);
        Assert.Equal(LogLevel.Warning, _log.LatestRecord.Level);
    }

    [Fact]
    public async Task A_payload_it_cannot_read_is_dead_lettered_without_calling_anyone()
    {
        var receiver = new StubReceiver(HttpStatusCode.OK);

        await Handle(receiver, "not json");

        Assert.StartsWith("dead-lettered message-1: UnreadablePayload", Assert.Single(_actions.Settled), StringComparison.Ordinal);
        Assert.Empty(receiver.Received);
    }

    private async Task Handle(StubReceiver receiver, string body)
    {
        using var http = new HttpClient(receiver) { BaseAddress = new Uri("https://partner.example/hooks") };
        var sender = new WebhookSender(http, new WebhookSignature("whsec_MfKQ9r8GKYqrTwjUPD8ILPZIo2LaLaSw"), TimeProvider.System);
        var message = ServiceBusModelFactory.ServiceBusReceivedMessage(
            BinaryData.FromString(body), messageId: "message-1", subject: "ledger.transfer.failed.v1", deliveryCount: 1);

        await new TransferWebhooks(sender, _log).RunAsync(message, _actions, TestContext.Current.CancellationToken);
    }

    private sealed class SettledMessages : ServiceBusMessageActions
    {
        public List<string> Settled { get; } = [];

        public override Task CompleteMessageAsync(ServiceBusReceivedMessage message, CancellationToken cancellationToken = default)
        {
            Settled.Add($"completed {message.MessageId}");
            return Task.CompletedTask;
        }

        public override Task DeadLetterMessageAsync(
            ServiceBusReceivedMessage message,
            Dictionary<string, object>? propertiesToModify = null,
            string? deadLetterReason = null,
            string? deadLetterErrorDescription = null,
            CancellationToken cancellationToken = default)
        {
            Settled.Add($"dead-lettered {message.MessageId}: {deadLetterReason}, {deadLetterErrorDescription}");
            return Task.CompletedTask;
        }
    }
}
