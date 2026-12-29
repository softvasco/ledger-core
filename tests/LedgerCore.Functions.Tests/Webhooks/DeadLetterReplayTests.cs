using System.Net;
using Azure.Messaging.ServiceBus;
using LedgerCore.Functions.Webhooks;
using Microsoft.Extensions.Logging.Abstractions;

namespace LedgerCore.Functions.Tests.Webhooks;

public class DeadLetterReplayTests
{
    private const string Failed = """{"transferId":"019b0000-0000-7000-8000-000000000001","reason":"account.frozen","occurredAt":"2026-12-29T18:00:00+00:00"}""";

    [Fact]
    public async Task A_delivered_one_leaves_the_queue_and_the_rest_go_back()
    {
        var queue = new DeadLetters(Message(1), Message(2, "not json"), Message(3));

        var result = await Replay(queue, 10, HttpStatusCode.OK, HttpStatusCode.Gone);

        Assert.Equal(new ReplayResult(Delivered: 1, Refused: 1, Unreadable: 1, ReceiverUnavailable: false), result);
        Assert.Equal(["completed 1", "released 2", "released 3"], queue.Settled);
    }

    [Fact]
    public async Task It_stops_at_the_first_sign_that_the_partner_is_down()
    {
        var queue = new DeadLetters(Message(1), Message(2));

        var result = await Replay(queue, 10, HttpStatusCode.ServiceUnavailable);

        Assert.True(result.ReceiverUnavailable);
        Assert.Equal(["released 1"], queue.Settled);
    }

    [Fact]
    public async Task It_never_takes_more_than_it_was_asked_to()
    {
        var queue = new DeadLetters(Message(1), Message(2), Message(3));

        var result = await Replay(queue, 2, HttpStatusCode.OK, HttpStatusCode.OK);

        Assert.Equal(2, result.Delivered);
        Assert.Equal(["completed 1", "completed 2"], queue.Settled);
    }

    [Fact]
    public async Task A_refused_one_that_comes_round_again_is_not_sent_twice()
    {
        var queue = new DeadLetters(Message(1), Message(1));

        var result = await Replay(queue, 10, HttpStatusCode.Gone);

        Assert.Equal(1, result.Refused);
        Assert.Equal(["released 1"], queue.Settled);
    }

    // one answer per expected call, so an extra call fails the test
    private static async Task<ReplayResult> Replay(DeadLetters queue, int max, params HttpStatusCode[] answers)
    {
        var next = new Queue<HttpStatusCode>(answers);
        using var receiver = new StubReceiver(_ => Task.FromResult(new HttpResponseMessage(next.Dequeue())));
        using var http = new HttpClient(receiver) { BaseAddress = new Uri("https://partner.example/hooks") };
        var sender = new WebhookSender(http, new WebhookSignature("whsec_MfKQ9r8GKYqrTwjUPD8ILPZIo2LaLaSw"), TimeProvider.System);
        return await new DeadLetterReplay(new Client(queue), sender, NullLogger<DeadLetterReplay>.Instance)
            .RunAsync(max, TestContext.Current.CancellationToken);
    }

    private static ServiceBusReceivedMessage Message(long number, string body = Failed) =>
        ServiceBusModelFactory.ServiceBusReceivedMessage(
            BinaryData.FromString(body), messageId: $"message-{number}", subject: "ledger.transfer.failed.v1", sequenceNumber: number);

    private sealed class Client(DeadLetters queue) : ServiceBusClient
    {
        public override ServiceBusReceiver CreateReceiver(string topicName, string subscriptionName, ServiceBusReceiverOptions options)
        {
            Assert.Equal(("ledger.events", "webhooks", SubQueue.DeadLetter), (topicName, subscriptionName, options.SubQueue));
            return queue;
        }
    }

    private sealed class DeadLetters(params ServiceBusReceivedMessage[] messages) : ServiceBusReceiver
    {
        private readonly Queue<ServiceBusReceivedMessage> _waiting = new(messages);

        public List<string> Settled { get; } = [];

        public override Task<ServiceBusReceivedMessage> ReceiveMessageAsync(TimeSpan? maxWaitTime = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(_waiting.TryDequeue(out var message) ? message : null!);

        public override Task CompleteMessageAsync(ServiceBusReceivedMessage message, CancellationToken cancellationToken = default)
        {
            Settled.Add($"completed {message.SequenceNumber}");
            return Task.CompletedTask;
        }

        public override Task AbandonMessageAsync(
            ServiceBusReceivedMessage message, IDictionary<string, object>? propertiesToModify = null, CancellationToken cancellationToken = default)
        {
            Settled.Add($"released {message.SequenceNumber}");
            return Task.CompletedTask;
        }

        public override Task CloseAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
