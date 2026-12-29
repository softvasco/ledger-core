using System.Text.Json;
using Azure.Messaging.ServiceBus;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;

namespace LedgerCore.Functions.Webhooks;

/// <summary>Tells a partner's endpoint how each transfer ended. The message is completed only after a 2xx.</summary>
internal sealed partial class TransferWebhooks(WebhookSender sender, ILogger<TransferWebhooks> logger)
{
    public const string Topic = "ledger.events";
    public const string Subscription = "webhooks";
    public const string UnreadablePayload = "UnreadablePayload";
    public const string RefusedByReceiver = "RefusedByReceiver";

    [Function(nameof(TransferWebhooks))]
    public async Task RunAsync(
        [ServiceBusTrigger(Topic, Subscription, Connection = "ServiceBus", AutoCompleteMessages = false)] ServiceBusReceivedMessage message,
        ServiceBusMessageActions actions,
        CancellationToken cancellationToken)
    {
        WebhookPayload payload;
        try
        {
            payload = WebhookPayload.Read(message.Subject, message.Body);
        }
        catch (JsonException exception)
        {
            LogUnreadable(exception, message.MessageId, message.Subject);
            await DeadLetterAsync(UnreadablePayload, exception.Message).ConfigureAwait(false);
            return;
        }

        var result = await sender.SendAsync(message.MessageId, payload, cancellationToken).ConfigureAwait(false);
        switch (result.Outcome)
        {
            case WebhookOutcome.Delivered:
                await actions.CompleteMessageAsync(message, cancellationToken).ConfigureAwait(false);
                break;

            case WebhookOutcome.Refused:
                LogRefused(message.MessageId, message.Subject, result.Detail);
                await DeadLetterAsync(RefusedByReceiver, result.Detail).ConfigureAwait(false);
                break;

            default:
                // not settled on purpose. Throwing or abandoning brings the message back at once and burns the ten
                // deliveries in seconds; left alone it comes back when its one minute lock runs out
                LogUnavailable(message.MessageId, message.Subject, result.Detail, message.DeliveryCount);
                break;
        }

        Task DeadLetterAsync(string reason, string description) =>
            actions.DeadLetterMessageAsync(
                message, deadLetterReason: reason, deadLetterErrorDescription: description, cancellationToken: cancellationToken);
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Error, Message = "Dead-lettered message {MessageId} ({Type}): the payload can't be read")]
    private partial void LogUnreadable(Exception exception, string messageId, string type);

    [LoggerMessage(EventId = 2, Level = LogLevel.Error, Message = "Dead-lettered message {MessageId} ({Type}): the receiver answered {Detail}")]
    private partial void LogRefused(string messageId, string type, string detail);

    [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "Webhook for message {MessageId} ({Type}) not delivered: {Detail}, delivery {DeliveryCount}")]
    private partial void LogUnavailable(string messageId, string type, string detail, int deliveryCount);
}
