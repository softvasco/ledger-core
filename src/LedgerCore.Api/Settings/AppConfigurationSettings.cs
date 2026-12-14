namespace LedgerCore.Api.Settings;

/// <summary>Shared settings from Azure App Configuration, on top of the API's own files.</summary>
public static class AppConfigurationSettings
{
    public const string ConnectionName = "AppConfig";
    public const string KeyPrefix = "Ledger:";

    // Ledger:RateLimiting:PermitLimit lands as RateLimiting:PermitLimit; no connection, no change
    public static IHostApplicationBuilder AddLedgerAppConfiguration(this IHostApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        if (builder.Configuration.GetConnectionString(ConnectionName) is not { Length: > 0 })
        {
            return builder;
        }

        // not optional: a store that is set but unreachable stops the start, not run on defaults
        builder.AddAzureAppConfiguration(
            ConnectionName,
            configureOptions: options => options.Select(KeyPrefix + "*").TrimKeyPrefix(KeyPrefix));
        return builder;
    }
}
