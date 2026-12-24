using System.Diagnostics;
using System.Text.Json;
using Azure.Messaging.ServiceBus;
using LedgerCore.Application.Diagnostics;
using LedgerCore.Infrastructure.Messaging.Activity;
using OutboxKit;

namespace LedgerCore.Api.Messaging;

/// <summary>Feeds the account activity table from the events topic; the message is completed only after the commit.</summary>
internal sealed partial class ActivityConsumer(
    ServiceBusClient client,
    AccountActivityRecorder recorder,
    ActivitySubscription subscription,
    LedgerMetrics metrics,
    ILogger<ActivityConsumer> logger) : BackgroundService
{
    public const string UnreadablePayload = "UnreadablePayload";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // completing by hand: a crash between commit and complete only means a redelivery, which the inbox skips
        await using var processor = client.CreateProcessor(
            subscription.Topic, subscription.Name, new ServiceBusProcessorOptions { AutoCompleteMessages = false });
        processor.ProcessMessageAsync += HandleAsync;
        processor.ProcessErrorAsync += LogErrorAsync;

        await processor.StartProcessingAsync(stoppingToken).ConfigureAwait(false);
        try
        {
            await Task.Delay(Timeout.Infinite, stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // stopping only once the start has finished or been cancelled, so the two never race
        }

        await processor.StopProcessingAsync(CancellationToken.None).ConfigureAwait(false);
    }

    private async Task HandleAsync(ProcessMessageEventArgs args)
    {
        var message = args.Message;
        message.ApplicationProperties.TryGetValue(OutboxTracing.TraceParentHeader, out var traceParent);
        using var span = OutboxTracing.StartProcess(message.Subject, message.MessageId, traceParent as string);
        bool recorded;
        try
        {
            recorded = await recorder.RecordAsync(message.MessageId, message.Subject, message.Body.ToString(), args.CancellationToken)
                .ConfigureAwait(false);
        }
        catch (JsonException exception)
        {
            // the same bytes fail the same way every time, so nine more deliveries would only delay the alert
            span?.SetStatus(ActivityStatusCode.Error, UnreadablePayload);
            LogPoison(exception, message.MessageId, message.Subject);
            metrics.MessageDeadLettered(AccountActivityRecorder.Consumer, UnreadablePayload);
            await args.DeadLetterMessageAsync(message, UnreadablePayload, exception.Message, args.CancellationToken)
                .ConfigureAwait(false);
            return;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            span?.SetStatus(ActivityStatusCode.Error, exception.Message);
            throw;
        }

        if (!recorded)
        {
            LogDuplicate(message.MessageId, message.Subject);
        }

        await args.CompleteMessageAsync(message, args.CancellationToken).ConfigureAwait(false);
    }

    private Task LogErrorAsync(ProcessErrorEventArgs args)
    {
        LogFailure(args.Exception, args.ErrorSource, args.EntityPath);
        return Task.CompletedTask;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Skipped message {MessageId} ({Type}): already recorded")]
    private partial void LogDuplicate(string messageId, string type);

    [LoggerMessage(EventId = 1, Level = LogLevel.Error, Message = "Dead-lettered message {MessageId} ({Type}): the payload can't be read")]
    private partial void LogPoison(Exception exception, string messageId, string type);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Activity consumer failed in {Source} on {EntityPath}")]
    private partial void LogFailure(Exception exception, ServiceBusErrorSource source, string entityPath);
}

internal sealed record ActivitySubscription(string Topic, string Name);
