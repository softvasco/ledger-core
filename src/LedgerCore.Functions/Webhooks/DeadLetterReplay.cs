using System.Text.Json;
using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.Logging;

namespace LedgerCore.Functions.Webhooks;

/// <summary>What a replay did. Everything that isn't delivered is still in the dead-letter queue.</summary>
internal sealed record ReplayResult(int Delivered, int Refused, int Unreadable, bool ReceiverUnavailable);

/// <summary>Sends dead-lettered webhooks again, straight from the dead-letter queue.</summary>
internal sealed partial class DeadLetterReplay(ServiceBusClient client, WebhookSender sender, ILogger<DeadLetterReplay> logger)
{
    private static readonly TimeSpan EmptyQueueWait = TimeSpan.FromSeconds(3);

    public async Task<ReplayResult> RunAsync(int max, CancellationToken cancellationToken)
    {
        // not back through the topic: every other subscription would get the event a second time
        await using var receiver = client.CreateReceiver(
            TransferWebhooks.Topic, TransferWebhooks.Subscription, new ServiceBusReceiverOptions { SubQueue = SubQueue.DeadLetter });

        var result = new ReplayResult(0, 0, 0, ReceiverUnavailable: false);
        var kept = new List<ServiceBusReceivedMessage>();
        var seen = new HashSet<long>();

        while (seen.Count < max && !result.ReceiverUnavailable)
        {
            var message = await receiver.ReceiveMessageAsync(EmptyQueueWait, cancellationToken).ConfigureAwait(false);
            if (message is null)
            {
                break;
            }

            // one we kept is back because its lock ran out, so the rest of the queue has been tried
            if (!seen.Add(message.SequenceNumber))
            {
                kept.RemoveAll(m => m.SequenceNumber == message.SequenceNumber);
                kept.Add(message);
                break;
            }

            var outcome = await SendAsync(message, cancellationToken).ConfigureAwait(false);
            if (outcome == WebhookOutcome.Delivered)
            {
                await receiver.CompleteMessageAsync(message, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                kept.Add(message);
            }

            result = outcome switch
            {
                WebhookOutcome.Delivered => result with { Delivered = result.Delivered + 1 },
                WebhookOutcome.Refused => result with { Refused = result.Refused + 1 },
                WebhookOutcome.Unavailable => result with { ReceiverUnavailable = true },
                _ => result with { Unreadable = result.Unreadable + 1 },
            };
        }

        await ReleaseAsync(receiver, kept, cancellationToken).ConfigureAwait(false);
        return result;
    }

    /// <returns>Null when the payload can't be read.</returns>
    private async Task<WebhookOutcome?> SendAsync(ServiceBusReceivedMessage message, CancellationToken cancellationToken)
    {
        WebhookPayload payload;
        try
        {
            payload = WebhookPayload.Read(message.Subject, message.Body);
        }
        catch (JsonException)
        {
            return null;
        }

        var result = await sender.SendAsync(message.MessageId, payload, cancellationToken).ConfigureAwait(false);
        LogReplayed(message.MessageId, message.Subject, result.Detail);
        return result.Outcome;
    }

    private static async Task ReleaseAsync(
        ServiceBusReceiver receiver, List<ServiceBusReceivedMessage> kept, CancellationToken cancellationToken)
    {
        foreach (var message in kept)
        {
            try
            {
                await receiver.AbandonMessageAsync(message, cancellationToken: cancellationToken).ConfigureAwait(false);
            }
            catch (ServiceBusException exception) when (exception.Reason == ServiceBusFailureReason.MessageLockLost)
            {
                // already released
            }
        }
    }

    [LoggerMessage(EventId = 4, Level = LogLevel.Information, Message = "Replayed webhook for message {MessageId} ({Type}): {Detail}")]
    private partial void LogReplayed(string messageId, string type, string detail);
}
