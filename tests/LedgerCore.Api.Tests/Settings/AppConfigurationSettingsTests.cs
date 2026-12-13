using System.Net.Http.Json;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using LedgerCore.Api.RateLimiting;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace LedgerCore.Api.Tests.Settings;

public sealed class AppConfigurationEmulator : IAsyncLifetime
{
    private const int Port = 8483;
    private const string ApiVersion = "2023-11-01";

    // the image and anonymous mode Aspire's RunAsEmulator uses
    private readonly IContainer _container = new ContainerBuilder("mcr.microsoft.com/azure-app-configuration/app-configuration-emulator:1.2.0")
        .WithEnvironment("Tenant__AnonymousAuthEnabled", "true")
        .WithEnvironment("Authentication__Anonymous__AnonymousUserRole", "Owner")
        .WithPortBinding(Port, true)
        .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPort(Port).ForPath("/kv")))
        .Build();

    private Uri Endpoint => new($"http://{_container.Hostname}:{_container.GetMappedPublicPort(Port)}");

    // the same shape Aspire hands the API for the emulator
    public string ConnectionString => $"Endpoint={Endpoint};Id=anonymous;Secret=abcdefghijklmnopqrstuvwxyz1234567890;Anonymous=True";

    public async ValueTask InitializeAsync() => await _container.StartAsync();

    public async ValueTask DisposeAsync() => await _container.DisposeAsync();

    public async Task SetAsync(string key, string value, CancellationToken cancellationToken)
    {
        using var http = new HttpClient { BaseAddress = Endpoint };
        using var response = await http.PutAsJsonAsync($"/kv/{key}?api-version={ApiVersion}", new { value }, cancellationToken);
        response.EnsureSuccessStatusCode();
    }
}

public class AppConfigurationSettingsTests(AppConfigurationEmulator emulator) : IClassFixture<AppConfigurationEmulator>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_key_under_the_ledger_prefix_overrides_the_api_default()
    {
        await emulator.SetAsync("Ledger:RateLimiting:PermitLimit", "7", Token);
        await using var api = new Api(emulator.ConnectionString);

        Assert.Equal(7, Limits(api).PermitLimit);
    }

    [Fact]
    public async Task Keys_outside_the_prefix_are_not_loaded()
    {
        await emulator.SetAsync("Other:RateLimiting:Window", "00:00:05", Token);
        await using var api = new Api(emulator.ConnectionString);

        Assert.Equal(TimeSpan.FromMinutes(1), Limits(api).Window);
    }

    [Fact]
    public async Task Without_a_connection_string_the_api_runs_on_its_own_settings()
    {
        await using var api = new Api(connectionString: null);

        Assert.Equal(600, Limits(api).PermitLimit);
    }

    private static ClientRateLimitOptions Limits(Api api) =>
        api.Services.GetRequiredService<IOptions<ClientRateLimitOptions>>().Value;

    private sealed class Api(string? connectionString) : LedgerApi
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            if (connectionString is not null)
            {
                builder.UseSetting("ConnectionStrings:AppConfig", connectionString);
            }
        }
    }
}
