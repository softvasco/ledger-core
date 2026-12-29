using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;

namespace LedgerCore.Functions.Webhooks;

/// <summary>For a person, once the partner has fixed whatever made it refuse. Nothing calls it on its own.</summary>
internal sealed class ReplayWebhooks(DeadLetterReplay replay)
{
    // each one can take the full ten second timeout, and Azure cuts an HTTP request off at 230 seconds
    private const int Limit = 20;

    [Function(nameof(ReplayWebhooks))]
    public async Task<HttpResponseData> RunAsync(
        [HttpTrigger(AuthorizationLevel.Function, "post", Route = "webhooks/replay")] HttpRequestData request,
        CancellationToken cancellationToken)
    {
        var text = request.Query["max"];
        var max = Limit;
        if (text is not null && (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out max) || max is < 1 or > Limit))
        {
            return await JsonAsync(HttpStatusCode.BadRequest, new { error = $"max must be from 1 to {Limit}" }).ConfigureAwait(false);
        }

        var result = await replay.RunAsync(max, cancellationToken).ConfigureAwait(false);
        return await JsonAsync(HttpStatusCode.OK, result).ConfigureAwait(false);

        async Task<HttpResponseData> JsonAsync<T>(HttpStatusCode status, T body)
        {
            var response = request.CreateResponse(status);
            response.Headers.Add("Content-Type", "application/json");
            await response.WriteStringAsync(JsonSerializer.Serialize(body, JsonSerializerOptions.Web), cancellationToken).ConfigureAwait(false);
            return response;
        }
    }
}
