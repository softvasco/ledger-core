using System.Net;

namespace LedgerCore.Functions.Tests.Webhooks;

internal sealed record ReceivedWebhook(Uri? Url, IReadOnlyDictionary<string, string> Headers, string Body);

/// <summary>Stands in for the partner's endpoint and keeps what it was sent.</summary>
internal sealed class StubReceiver(Func<CancellationToken, Task<HttpResponseMessage>> answer) : HttpMessageHandler
{
    public StubReceiver(HttpStatusCode status)
        : this(_ => Task.FromResult(new HttpResponseMessage(status)))
    {
    }

    public List<ReceivedWebhook> Received { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Received.Add(new ReceivedWebhook(
            request.RequestUri,
            request.Headers.ToDictionary(h => h.Key, h => string.Join(',', h.Value)),
            await request.Content!.ReadAsStringAsync(cancellationToken)));
        return await answer(cancellationToken);
    }
}
