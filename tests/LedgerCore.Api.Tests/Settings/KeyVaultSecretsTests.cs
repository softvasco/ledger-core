using Azure.Security.KeyVault.Secrets;
using LedgerCore.Api.Settings;
using Microsoft.AspNetCore.Builder;

namespace LedgerCore.Api.Tests.Settings;

public class KeyVaultSecretsTests
{
    private readonly LedgerSecretManager _manager = new();

    [Fact]
    public void A_secret_under_the_ledger_prefix_maps_to_a_configuration_key()
    {
        var secret = Secret("Ledger--ConnectionStrings--Ledger", "Server=db;Password=x");

        Assert.True(_manager.Load(secret.Properties));
        Assert.Equal("ConnectionStrings:Ledger", _manager.GetKey(secret));
    }

    [Fact]
    public void Secrets_outside_the_prefix_are_skipped()
    {
        var secret = Secret("Billing--ApiKey", "abc");

        Assert.False(_manager.Load(secret.Properties));
    }

    [Fact]
    public void Disabled_secrets_are_skipped()
    {
        var secret = Secret("Ledger--ConnectionStrings--Ledger", "old", enabled: false);

        Assert.False(_manager.Load(secret.Properties));
    }

    [Fact]
    public void Without_a_vault_uri_no_secret_source_is_added()
    {
        var builder = WebApplication.CreateBuilder();
        var before = builder.Configuration.Sources.Count;

        builder.AddLedgerKeyVault();

        Assert.Equal(before, builder.Configuration.Sources.Count);
    }

    private static KeyVaultSecret Secret(string name, string value, bool enabled = true)
    {
        var properties = SecretModelFactory.SecretProperties(name: name, vaultUri: new Uri("https://ledger.vault.azure.net/"));
        properties.Enabled = enabled;
        return SecretModelFactory.KeyVaultSecret(properties, value);
    }
}
