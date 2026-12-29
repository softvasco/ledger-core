using System.ComponentModel.DataAnnotations;

namespace LedgerCore.Functions.Webhooks;

internal sealed class WebhookOptions
{
    public const string Section = "Webhooks";

    [Required]
    public Uri? Url { get; set; }

    /// <summary>The key both sides sign with, in base64, with or without the whsec_ prefix.</summary>
    [Required]
    public string Secret { get; set; } = string.Empty;

    // well under the one minute message lock, so a slow receiver can't outlive it
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(10);
}
