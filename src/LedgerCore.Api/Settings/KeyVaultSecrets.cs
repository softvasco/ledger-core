using Azure.Extensions.AspNetCore.Configuration.Secrets;
using Azure.Security.KeyVault.Secrets;

namespace LedgerCore.Api.Settings;

/// <summary>Secrets from Azure Key Vault when a vault is set, local sources otherwise.</summary>
public static class KeyVaultSecrets
{
    public const string ConnectionName = "KeyVault";

    public static IHostApplicationBuilder AddLedgerKeyVault(this IHostApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        if (builder.Configuration.GetConnectionString(ConnectionName) is not { Length: > 0 })
        {
            return builder;
        }

        // the vault wins over appsettings and environment, so it goes last
        builder.Configuration.AddAzureKeyVaultSecrets(
            ConnectionName,
            options: new AzureKeyVaultConfigurationOptions { Manager = new LedgerSecretManager() });
        return builder;
    }
}

/// <summary>Loads only Ledger-- secrets, so one vault can serve more than one app.</summary>
public sealed class LedgerSecretManager : KeyVaultSecretManager
{
    private const string Prefix = "Ledger--";

    public override bool Load(SecretProperties secret)
    {
        ArgumentNullException.ThrowIfNull(secret);
        return secret.Enabled is true && secret.Name.StartsWith(Prefix, StringComparison.Ordinal);
    }

    public override string GetKey(KeyVaultSecret secret)
    {
        ArgumentNullException.ThrowIfNull(secret);
        // the base turns -- into :, so Ledger--A--B arrives here as Ledger:A:B
        return base.GetKey(secret)[AppConfigurationSettings.KeyPrefix.Length..];
    }
}
