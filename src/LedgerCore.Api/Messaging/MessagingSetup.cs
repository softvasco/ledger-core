using Azure.Messaging.ServiceBus;
using LedgerCore.Api.Storage;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using OutboxKit;
using OutboxKit.AzureServiceBus;

namespace LedgerCore.Api.Messaging;

internal static class MessagingSetup
{
    public const string ConnectionStringName = "ServiceBus";
    public const string TopicSetting = "Messaging:Topic";
    public const string DefaultTopic = "ledger.events";
    public const string OutboxSection = "Outbox";

    /// <summary>With ConnectionStrings:ServiceBus, the topic sender, and the outbox relay if there is a database.</summary>
    public static IServiceCollection AddLedgerMessaging(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString(ConnectionStringName);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return services;
        }

        var topic = configuration[TopicSetting];
        if (string.IsNullOrWhiteSpace(topic))
        {
            topic = DefaultTopic;
        }

        // the client owns the AMQP connection, so one per process and every sender shares it
        services.AddSingleton(_ => new ServiceBusClient(connectionString));
        services.AddSingleton(sp => sp.GetRequiredService<ServiceBusClient>().CreateSender(topic));

        // in memory there is no outbox table to read from
        if (string.IsNullOrWhiteSpace(configuration.GetConnectionString(StorageSetup.ConnectionStringName)))
        {
            return services;
        }

        services.AddServiceBusTransport(options => options.EntityName = topic);
        services.AddOutboxDispatcher(options => configuration.GetSection(OutboxSection).Bind(options));

        // degraded, not unhealthy: the ledger still takes money while messages wait in the table
        services.AddHealthChecks()
            .AddOutboxDispatcher(failureStatus: HealthStatus.Degraded)
            .AddOutboxBacklog(failureStatus: HealthStatus.Degraded);
        return services;
    }
}
