using System.Collections.Frozen;
using System.Text.Json.Nodes;
using LedgerCore.Application.EventStore;
using LedgerCore.Application.PersonalData;
using LedgerCore.Infrastructure.EventStore;

namespace LedgerCore.Infrastructure.PersonalData;

/// <summary>Encrypts personal fields of stored events with their stream's key (ADR-0020).</summary>
public sealed class PersonalDataProtector
{
    // stored event name to its personal fields; the subject is the stream's aggregate
    private static readonly FrozenDictionary<string, string[]> PersonalFields = new Dictionary<string, string[]>
    {
        ["account_opened"] = ["iban"],
    }.ToFrozenDictionary(StringComparer.Ordinal);

    private readonly IPersonalDataKeys _keys;

    public PersonalDataProtector(IPersonalDataKeys keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        _keys = keys;
    }

    public async ValueTask<SerializedEvent> ProtectAsync(
        StreamId stream,
        SerializedEvent serialized,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(serialized);
        if (!PersonalFields.TryGetValue(serialized.EventType, out var fields))
        {
            return serialized;
        }

        var json = Parse(serialized.Json);
        var key = await _keys.GetOrCreateAsync(stream.Id, cancellationToken).ConfigureAwait(false);
        foreach (var field in fields)
        {
            if (json[field]?.GetValue<string>() is { } plain && !PersonalDataCipher.IsProtected(plain))
            {
                json[field] = PersonalDataCipher.Protect(plain, key, stream.Id);
            }
        }

        return serialized with { Json = json.ToJsonString() };
    }

    /// <summary>Decrypts the personal fields; one whose key was deleted reads as null.</summary>
    public async ValueTask<string> UnprotectAsync(
        StreamId stream,
        string eventType,
        string json,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(json);
        if (!PersonalFields.TryGetValue(eventType, out var fields))
        {
            return json;
        }

        var node = Parse(json);
        var changed = false;
        byte[]? key = null;
        foreach (var field in fields)
        {
            // values written before encryption are plain and read as they are
            if (node[field]?.GetValue<string>() is not { } stored || !PersonalDataCipher.IsProtected(stored))
            {
                continue;
            }

            key ??= await _keys.FindAsync(stream.Id, cancellationToken).ConfigureAwait(false);
            node[field] = key is null ? null : PersonalDataCipher.Unprotect(stored, key, stream.Id);
            changed = true;
        }

        return changed ? node.ToJsonString() : json;
    }

    private static JsonObject Parse(string json) =>
        JsonNode.Parse(json) as JsonObject
        ?? throw new InvalidOperationException("A stored event must be a JSON object.");
}
