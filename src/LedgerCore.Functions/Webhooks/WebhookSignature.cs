using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace LedgerCore.Functions.Webhooks;

/// <summary>Signs a webhook the way standardwebhooks.com describes, so receivers can use an existing library to check it.</summary>
internal sealed class WebhookSignature
{
    private const string SecretPrefix = "whsec_";
    private const int MinKeyBytes = 24;

    private readonly byte[] _key;

    public WebhookSignature(string secret)
    {
        ArgumentNullException.ThrowIfNull(secret);
        var encoded = secret.StartsWith(SecretPrefix, StringComparison.Ordinal) ? secret[SecretPrefix.Length..] : secret;
        _key = Convert.FromBase64String(encoded);
        if (_key.Length < MinKeyBytes)
        {
            throw new FormatException($"The webhook secret needs at least {MinKeyBytes} bytes.");
        }
    }

    public string Sign(string id, DateTimeOffset sentAt, string body)
    {
        var content = string.Create(CultureInfo.InvariantCulture, $"{id}.{sentAt.ToUnixTimeSeconds()}.{body}");
        return $"v1,{Convert.ToBase64String(HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(content)))}";
    }
}
