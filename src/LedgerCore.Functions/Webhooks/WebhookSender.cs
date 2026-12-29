using System.Globalization;
using System.Net;
using System.Text;

namespace LedgerCore.Functions.Webhooks;

internal enum WebhookOutcome
{
    Delivered,

    /// <summary>The receiver said no and would say it again.</summary>
    Refused,

    /// <summary>Down, slow or busy. Worth another try later.</summary>
    Unavailable,
}

internal sealed record WebhookResult(WebhookOutcome Outcome, string Detail);

/// <summary>Posts one signed event. The id stays the same on every try, so the receiver can drop repeats.</summary>
internal sealed class WebhookSender(HttpClient http, WebhookSignature signature, TimeProvider clock)
{
    public const string IdHeader = "webhook-id";
    public const string TimestampHeader = "webhook-timestamp";
    public const string SignatureHeader = "webhook-signature";

    public async Task<WebhookResult> SendAsync(string id, WebhookPayload payload, CancellationToken cancellationToken)
    {
        var body = payload.ToJson();
        var sentAt = clock.GetUtcNow();

        using var request = new HttpRequestMessage(HttpMethod.Post, (Uri?)null)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        request.Headers.Add(IdHeader, id);
        request.Headers.Add(TimestampHeader, sentAt.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));
        request.Headers.Add(SignatureHeader, signature.Sign(id, sentAt, body));

        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            return new WebhookResult(Classify(response), $"HTTP {(int)response.StatusCode}");
        }
        catch (HttpRequestException exception)
        {
            return new WebhookResult(WebhookOutcome.Unavailable, exception.HttpRequestError.ToString());
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new WebhookResult(WebhookOutcome.Unavailable, "Timeout");
        }
    }

    private static WebhookOutcome Classify(HttpResponseMessage response) => response.StatusCode switch
    {
        _ when response.IsSuccessStatusCode => WebhookOutcome.Delivered,
        HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError => WebhookOutcome.Unavailable,
        _ => WebhookOutcome.Refused,
    };
}
