using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Azure;
using Aspire.Hosting.Dotnet;

namespace LedgerCore.AppHost;

/// <summary>The API, its stores, the Azure emulators, Keycloak and the back office.</summary>
public static class LedgerResources
{
    public const string ProviderSetting = "Storage:Provider";
    public const string SqlServer = "SqlServer";
    public const string PostgreSql = "PostgreSql";
    public const string Realm = "ledger";
    public const string AdminClientId = "ledger-admin";
    public const string ApiAudience = "ledger-api";

    // local realm: a viewer, an operator and a user with no role
    public static IResourceBuilder<KeycloakResource> AddIdentity(this IDistributedApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.AddKeycloak("keycloak").WithRealmImport("./keycloak");
    }

    public static IResourceBuilder<DotnetProjectResource> AddLedger(
        this IDistributedApplicationBuilder builder, IResourceBuilder<KeycloakResource> keycloak)
    {
        ArgumentNullException.ThrowIfNull(builder);

        // SQL Server unless told otherwise, since the read model needs it anyway
        var provider = builder.Configuration[ProviderSetting] ?? SqlServer;
        var ledger = provider.Equals(SqlServer, StringComparison.OrdinalIgnoreCase)
            ? builder.AddSqlServer("sqlserver").AddDatabase("ledger").Resource
            : provider.Equals(PostgreSql, StringComparison.OrdinalIgnoreCase)
                ? (IResourceWithConnectionString)builder.AddPostgres("postgres").AddDatabase("ledger").Resource
                : throw new InvalidOperationException($"{ProviderSetting} is '{provider}'; use {SqlServer} or {PostgreSql}.");
        var database = builder.CreateResourceBuilder(ledger);

        var bus = builder.AddAzureServiceBus("servicebus").RunAsEmulator();
        var events = bus.AddServiceBusTopic("ledger-events", "ledger.events");
        events.AddServiceBusSubscription("audit");
        events.AddServiceBusSubscription("activity");
        events.AddServiceBusSubscription("webhooks").WithProperties(subscription =>
        {
            subscription.Rules.Add(TypeRule("completed", "ledger.transfer.completed.v1"));
            subscription.Rules.Add(TypeRule("failed", "ledger.transfer.failed.v1"));
        });

        // empty locally, so the API runs on its appsettings until a key is added in the emulator
        var settings = builder.AddAzureAppConfiguration("appconfig").RunAsEmulator();

        // the API reads ConnectionStrings:Ledger, ServiceBus and AppConfig, as without Aspire
        return builder.AddDotnetProject("api", "../LedgerCore.Api/LedgerCore.Api.csproj")
            .WithEnvironment("Storage__Provider", provider)
            .WithReference(database, "Ledger")
            .WaitFor(database)
            .WithReference(bus, "ServiceBus")
            .WaitFor(bus)
            .WithReference(settings, "AppConfig")
            .WaitFor(settings)
            .WaitFor(keycloak)
            .WithEnvironment("Auth__Authority", RealmUrl(keycloak))
            .WithEnvironment("Auth__Audience", ApiAudience)
            .WithEnvironment("Auth__RequireHttpsMetadata", "false")
            .WithExternalHttpEndpoints();
    }

    public static IResourceBuilder<DotnetProjectResource> AddBackOffice(
        this IDistributedApplicationBuilder builder,
        IResourceBuilder<DotnetProjectResource> api,
        IResourceBuilder<KeycloakResource> keycloak)
    {
        ArgumentNullException.ThrowIfNull(builder);

        return builder.AddDotnetProject("admin", "../LedgerCore.Admin/LedgerCore.Admin.csproj")
            .WithReference(api)
            .WaitFor(api)
            .WaitFor(keycloak)
            .WithEnvironment("Oidc__Authority", RealmUrl(keycloak))
            .WithEnvironment("Oidc__ClientId", AdminClientId)
            .WithEnvironment("Oidc__RequireHttpsMetadata", "false")
            .WithExternalHttpEndpoints();
    }

    private static AzureServiceBusRule TypeRule(string name, string type) =>
        new(name) { CorrelationFilter = new AzureServiceBusCorrelationFilter { Subject = type } };

    private static ReferenceExpression RealmUrl(IResourceBuilder<KeycloakResource> keycloak) =>
        ReferenceExpression.Create($"{keycloak.GetEndpoint("http")}/realms/{Realm}");
}
