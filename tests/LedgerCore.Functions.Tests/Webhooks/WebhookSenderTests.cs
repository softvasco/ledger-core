using System.Net;
using System.Text.Json;
using LedgerCore.Functions.Webhooks;
using Microsoft.Extensions.Time.Testing;

namespace LedgerCore.Functions.Tests.Webhooks;

public class WebhookSenderTests
{
    private const string Completed = """{"transferId":"019b0000-0000-7000-8000-000000000001","amount":12.3400,"currency":"EUR","occurredAt":"2026-12-29T18:00:00+00:00"}""";

    private static readonly DateTimeOffset Now = new(2026, 12, 29, 18, 0, 5, TimeSpan.Zero);
    private static readonly WebhookSignature Signature = new("whsec_MfKQ9r8GKYqrTwjUPD8ILPZIo2LaLaSw");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_receiver_gets_the_event_with_its_id_and_a_signature_over_what_was_sent()
    {
        var receiver = new StubReceiver(HttpStatusCode.NoContent);

        var result = await Send(receiver);

        Assert.Equal(WebhookOutcome.Delivered, result.Outcome);
        var sent = Assert.Single(receiver.Received);
        Assert.Equal("https://partner.example/hooks", sent.Url?.ToString());
        Assert.Equal("message-1", sent.Headers[WebhookSender.IdHeader]);
        Assert.Equal("1798567205", sent.Headers[WebhookSender.TimestampHeader]);
        Assert.Equal(Signature.Sign("message-1", Now, sent.Body), sent.Headers[WebhookSender.SignatureHeader]);
    }

    [Fact]
    public async Task The_body_wraps_the_published_event_and_leaves_the_amount_as_it_was_written()
    {
        var receiver = new StubReceiver(HttpStatusCode.OK);

        await Send(receiver);

        Assert.Equal(
            $$"""{"type":"ledger.transfer.completed.v1","timestamp":"2026-12-29T18:00:00+00:00","data":{{Completed}}}""",
            Assert.Single(receiver.Received).Body);
    }

    [Theory]
    [InlineData(HttpStatusCode.Found)]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Gone)]
    public async Task An_answer_that_would_not_change_is_a_refusal(HttpStatusCode status)
    {
        var result = await Send(new StubReceiver(status));

        Assert.Equal(new WebhookResult(WebhookOutcome.Refused, $"HTTP {(int)status}"), result);
    }

    [Theory]
    [InlineData(HttpStatusCode.RequestTimeout)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task A_busy_or_broken_receiver_is_worth_another_try(HttpStatusCode status)
    {
        var result = await Send(new StubReceiver(status));

        Assert.Equal(new WebhookResult(WebhookOutcome.Unavailable, $"HTTP {(int)status}"), result);
    }

    [Fact]
    public async Task So_is_one_that_cannot_be_reached()
    {
        var result = await Send(new StubReceiver(_ => throw new HttpRequestException(HttpRequestError.ConnectionError)));

        Assert.Equal(new WebhookResult(WebhookOutcome.Unavailable, "ConnectionError"), result);
    }

    [Fact]
    public async Task And_one_that_takes_too_long()
    {
        var receiver = new StubReceiver(async token =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        var result = await Send(receiver, TimeSpan.FromMilliseconds(50));

        Assert.Equal(new WebhookResult(WebhookOutcome.Unavailable, "Timeout"), result);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"transferId":"019b0000-0000-7000-8000-000000000001"}""")]
    [InlineData("""{"occurredAt":"yesterday"}""")]
    public void A_body_that_is_not_one_of_our_events_cannot_be_read(string body) =>
        Assert.ThrowsAny<JsonException>(() => WebhookPayload.Read("ledger.transfer.completed.v1", BinaryData.FromString(body)));

    private static async Task<WebhookResult> Send(StubReceiver receiver, TimeSpan? timeout = null)
    {
        using var http = new HttpClient(receiver) { BaseAddress = new Uri("https://partner.example/hooks") };
        http.Timeout = timeout ?? TimeSpan.FromSeconds(10);
        var payload = WebhookPayload.Read("ledger.transfer.completed.v1", BinaryData.FromString(Completed));
        return await new WebhookSender(http, Signature, new FakeTimeProvider(Now)).SendAsync("message-1", payload, Token);
    }
}
