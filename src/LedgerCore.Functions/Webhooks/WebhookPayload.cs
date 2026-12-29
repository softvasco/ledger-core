using System.Text.Encodings.Web;
using System.Text.Json;

namespace LedgerCore.Functions.Webhooks;

/// <summary>What the receiver gets: the event type, when it happened and the contract as it was published.</summary>
internal sealed record WebhookPayload(string Type, DateTimeOffset Timestamp, JsonElement Data)
{
    // the body is never put in a page, and the default encoder would rewrite every + and accent in the event
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <exception cref="JsonException">The body isn't one of our events.</exception>
    public static WebhookPayload Read(string type, BinaryData body)
    {
        var data = JsonSerializer.Deserialize<JsonElement>(body);
        return data.ValueKind == JsonValueKind.Object
            && data.TryGetProperty("occurredAt", out var occurredAt)
            && occurredAt.ValueKind == JsonValueKind.String
            && occurredAt.TryGetDateTimeOffset(out var timestamp)
                ? new WebhookPayload(type, timestamp, data)
                : throw new JsonException($"The {type} payload has no occurredAt.");
    }

    public string ToJson() => JsonSerializer.Serialize(this, Options);
}
