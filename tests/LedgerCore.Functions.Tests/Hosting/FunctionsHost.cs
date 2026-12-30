using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using DotNet.Testcontainers;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Configurations;
using DotNet.Testcontainers.Containers;
using DotNet.Testcontainers.Networks;
using LedgerCore.Functions.Webhooks;
using Testcontainers.ServiceBus;

namespace LedgerCore.Functions.Tests.Hosting;

/// <summary>
/// The build output in the image Azure runs it on, reading from the Service Bus emulator. Set FUNCTIONS_IMAGE to run a
/// published image instead.
/// </summary>
public sealed class FunctionsHost : IAsyncLifetime
{
    private const string BusAlias = "servicebus";
    private const int HttpPort = 80;

    private readonly INetwork _network = new NetworkBuilder().Build();
    private readonly ServiceBusContainer _bus;
    private IContainer? _host;

    public FunctionsHost() =>
        _bus = new ServiceBusBuilder("mcr.microsoft.com/azure-messaging/servicebus-emulator:latest")
            .WithAcceptLicenseAgreement(true)
            .WithConfig(Path.Join(Root(), "deploy", "servicebus", "config.json"))
            .WithNetwork(_network)
            .WithNetworkAliases(BusAlias)
            .Build();

    public string Secret { get; } = $"whsec_{Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))}";

    public PartnerEndpoint Partner { get; } = new();

    public string FunctionKey { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));

    public Uri Address => new($"http://{_host!.Hostname}:{_host.GetMappedPublicPort(HttpPort)}");

    public string BusConnectionString => _bus.GetConnectionString();

    public async Task<string> LogsAsync() => _host is null ? string.Empty : (await _host.GetLogsAsync()).Stdout;

    public async ValueTask InitializeAsync()
    {
        await Partner.StartAsync();
        await TestcontainersSettings.ExposeHostPortsAsync(Partner.Port);
        await _bus.StartAsync();

        _host = App()
            .WithNetwork(_network)
            .WithResourceMapping(Encoding.UTF8.GetBytes(HostKeys()), FilePath.Of("/azure-functions-host/Secrets/host.json"))
            .WithPortBinding(HttpPort, assignRandomHostPort: true)
            // the image logs nothing to the console unless asked
            .WithEnvironment("AzureFunctionsJobHost__Logging__Console__IsEnabled", "true")
            .WithEnvironment("AzureWebJobsSecretStorageType", "files")
            .WithEnvironment("ServiceBus", $"Endpoint=sb://{BusAlias};SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;")
            .WithEnvironment("Webhooks__Url", $"http://host.testcontainers.internal:{Partner.Port}/hooks")
            .WithEnvironment("Webhooks__Secret", Secret)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("Job host started"))
            .Build();
        await _host.StartAsync();
    }

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }

        await _bus.DisposeAsync();
        await _network.DisposeAsync();
        await Partner.DisposeAsync();
    }

    private static ContainerBuilder App() =>
        Environment.GetEnvironmentVariable("FUNCTIONS_IMAGE") is { Length: > 0 } published
            ? new ContainerBuilder(published)
            : new ContainerBuilder($"mcr.microsoft.com/azure-functions/dotnet-isolated:4-dotnet-isolated{Environment.Version.Major}.0")
                .WithResourceMapping(DirectoryPath.Of(BuildOutput()), DirectoryPath.Of("/home/site/wwwroot"));

    private string HostKeys() => $$"""
        {
          "masterKey": { "name": "master", "value": "{{FunctionKey}}", "encrypted": false },
          "functionKeys": [{ "name": "default", "value": "{{FunctionKey}}", "encrypted": false }]
        }
        """;

    // same configuration and framework as this test run
    private static string BuildOutput() =>
        Path.Join(Root(), "src", "LedgerCore.Functions", Path.GetRelativePath(
            Path.Join(Root(), "tests", "LedgerCore.Functions.Tests"), AppContext.BaseDirectory));

    private static string Root([CallerFilePath] string testFile = "") =>
        Path.GetFullPath(Path.Join(Path.GetDirectoryName(testFile)!, "..", "..", ".."));
}
