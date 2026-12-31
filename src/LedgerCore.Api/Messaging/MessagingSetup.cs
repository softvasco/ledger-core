using Azure.Identity;
using Azure.Messaging.ServiceBus;
using LedgerCore.Api.Storage;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using OutboxKit;
using OutboxKit.AzureServiceBus;
using OutboxKit.Inbox;

namespace LedgerCore.Api.Messaging;

internal static class MessagingSetup
{
    public const string ConnectionStringName = "ServiceBus";
    public const string TopicSetting = "Messaging:Topic";
    public const string DefaultTopic = "ledger.events";
    public const string OutboxSection = "Outbox";
    public const string OutboxBacklogSection = "Outbox:Backlog";
    public const string OutboxRetentionSection = "Outbox:Retention";
    public const string InboxRetentionSection = "Inbox:Retention";
    public const string ActivitySubscriptionSetting = "Messaging:ActivitySubscription";
    public const string DefaultActivitySubscription = "activity";

    // a crash resends up to this many messages, and the inbox drops the copies
    private const int DefaultMarkBatchSize = 10;

    /// <summary>With ConnectionStrings:ServiceBus (a connection string or a namespace), the topic sender, and the outbox relay and activity consumer if there is a database.</summary>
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
        services.AddSingleton(_ => CreateClient(connectionString));
        services.AddSingleton(sp => sp.GetRequiredService<ServiceBusClient>().CreateSender(topic));

        // in memory there is no outbox table to read from
        if (string.IsNullOrWhiteSpace(configuration.GetConnectionString(StorageSetup.ConnectionStringName)))
        {
            return services;
        }

        services.AddServiceBusTransport(options => options.EntityName = topic);
        services.AddOutboxDispatcher(options =>
        {
            options.MarkBatchSize = DefaultMarkBatchSize;
            configuration.GetSection(OutboxSection).Bind(options);
        });
        services.AddOutboxBacklogMetrics(options => configuration.GetSection(OutboxBacklogSection).Bind(options));
        services.AddOutboxRetention(options => configuration.GetSection(OutboxRetentionSection).Bind(options));

        var activity = configuration[ActivitySubscriptionSetting];
        services.AddSingleton(new ActivitySubscription(
            topic, string.IsNullOrWhiteSpace(activity) ? DefaultActivitySubscription : activity));
        services.AddHostedService<ActivityConsumer>();
        services.AddInboxRetention(options => configuration.GetSection(InboxRetentionSection).Bind(options));

        // degraded, not unhealthy: the ledger still takes money while messages wait in the table
        services.AddHealthChecks()
            .AddOutboxDispatcher(failureStatus: HealthStatus.Degraded)
            .AddOutboxBacklog(failureStatus: HealthStatus.Degraded);
        return services;
    }

    // a bare namespace has no key in it, so the app signs in as itself
    private static ServiceBusClient CreateClient(string connectionString) =>
        connectionString.Contains("Endpoint=", StringComparison.OrdinalIgnoreCase)
            ? new ServiceBusClient(connectionString)
            : new ServiceBusClient(connectionString, new DefaultAzureCredential());
}
