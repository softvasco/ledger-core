using System.Data.Common;
using LedgerCore.Application.Accounts;
using LedgerCore.Application.EventStore;
using LedgerCore.Application.Idempotency;
using LedgerCore.Application.PersonalData;
using LedgerCore.Application.Projections;
using LedgerCore.Application.Snapshots;
using LedgerCore.Domain.Accounts;
using LedgerCore.Infrastructure.Accounts;
using LedgerCore.Infrastructure.EventStore;
using LedgerCore.Infrastructure.EventStore.Postgres;
using LedgerCore.Infrastructure.EventStore.Serialization;
using LedgerCore.Infrastructure.EventStore.SqlServer;
using LedgerCore.Infrastructure.Idempotency;
using LedgerCore.Infrastructure.Messaging;
using LedgerCore.Infrastructure.Messaging.Activity;
using LedgerCore.Infrastructure.PersonalData;
using LedgerCore.Infrastructure.ReadModels;
using LedgerCore.Infrastructure.Snapshots;
using Microsoft.Data.SqlClient;
using Npgsql;
using OutboxKit;
using OutboxKit.Inbox;
using OutboxKit.Stores;

namespace LedgerCore.Api.Storage;

internal static class StorageSetup
{
    public const string ConnectionStringName = "Ledger";

    // keys can sit in another database, so a restore of the events never brings a deleted key back
    public const string KeysConnectionStringName = "LedgerKeys";
    public const string ProviderSetting = "Storage:Provider";
    public const string PostgreSql = "PostgreSql";
    public const string SqlServer = "SqlServer";

    /// <summary>The database in Storage:Provider when ConnectionStrings:Ledger is set, in memory otherwise.</summary>
    public static IServiceCollection AddLedgerStorage(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString(ConnectionStringName);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            services.AddSingleton<IEventStore, InMemoryEventStore>();
            services.AddSingleton<ISnapshotStore<AccountSnapshot>, InMemorySnapshotStore<AccountSnapshot>>();
            services.AddSingleton<IIdempotencyStore, InMemoryIdempotencyStore>();
            services.AddSingleton<IPersonalDataKeys, InMemoryPersonalDataKeys>();
            AddInMemorySummaries(services);
            return services;
        }

        // both add their schema setup before the read model catch-up, which reads events on start
        services.AddSingleton<IEventSerializer, JsonEventSerializer>();
        services.AddSingleton<PersonalDataProtector>();
        services.AddSingleton(sp => LedgerOutbox.CreateFactory(sp.GetRequiredService<TimeProvider>()));
        var keysConnectionString = configuration.GetConnectionString(KeysConnectionStringName) ?? connectionString;
        var provider = configuration[ProviderSetting] ?? PostgreSql;
        if (provider.Equals(PostgreSql, StringComparison.OrdinalIgnoreCase))
        {
            AddPostgreSql(services, connectionString, keysConnectionString);
        }
        else if (provider.Equals(SqlServer, StringComparison.OrdinalIgnoreCase))
        {
            AddSqlServer(services, connectionString, keysConnectionString);
        }
        else
        {
            throw new InvalidOperationException($"{ProviderSetting} is '{provider}'; use {PostgreSql} or {SqlServer}.");
        }

        return services;
    }

    private static void AddPostgreSql(IServiceCollection services, string connectionString, string keysConnectionString)
    {
        services.AddSingleton(_ => NpgsqlDataSource.Create(connectionString));
        services.AddSingleton(sp => new PostgresPersonalDataKeys(
            keysConnectionString == connectionString
                ? sp.GetRequiredService<NpgsqlDataSource>()
                : NpgsqlDataSource.Create(keysConnectionString),
            sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<IPersonalDataKeys>(sp => sp.GetRequiredService<PostgresPersonalDataKeys>());
        services.AddSingleton<PostgresEventStore>();
        services.AddSingleton<IEventStore>(sp => sp.GetRequiredService<PostgresEventStore>());
        services.AddSingleton<ISnapshotStore<AccountSnapshot>>(sp =>
            PostgresSnapshotStore.ForAccounts(
                sp.GetRequiredService<NpgsqlDataSource>(), sp.GetRequiredService<PersonalDataProtector>()));
        services.AddSingleton<IIdempotencyStore, PostgresIdempotencyStore>();
        AddOutboxStore(services, sp => new PostgreSqlOutboxStore(sp.GetRequiredService<NpgsqlDataSource>(), new OutboxTable()));
        services.AddSingleton(sp => new AccountActivityRecorder(
            sp.GetRequiredService<NpgsqlDataSource>(),
            new PostgreSqlInbox(new InboxTable(), sp.GetRequiredService<TimeProvider>())));
        services.AddSingleton<IInboxRetentionStore>(sp =>
            new PostgreSqlInboxRetentionStore(sp.GetRequiredService<NpgsqlDataSource>(), new InboxTable()));
        services.AddHostedService(sp => new SchemaSetup(async cancellationToken =>
        {
            await sp.GetRequiredService<PostgresEventStore>().CreateSchemaAsync(cancellationToken);
            await sp.GetRequiredService<PostgresPersonalDataKeys>().CreateSchemaAsync(cancellationToken);
        }));
        AddInMemorySummaries(services);
    }

    private static void AddSqlServer(IServiceCollection services, string connectionString, string keysConnectionString)
    {
        services.AddSingleton(sp => new SqlServerPersonalDataKeys(keysConnectionString, sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<IPersonalDataKeys>(sp => sp.GetRequiredService<SqlServerPersonalDataKeys>());
        services.AddSingleton(sp => new SqlServerEventStore(
            connectionString,
            sp.GetRequiredService<IEventSerializer>(),
            sp.GetRequiredService<PersonalDataProtector>(),
            sp.GetRequiredService<OutboxMessageFactory>()));
        services.AddSingleton<IEventStore>(sp => sp.GetRequiredService<SqlServerEventStore>());
        services.AddSingleton<ISnapshotStore<AccountSnapshot>>(sp =>
            SqlServerSnapshotStore.ForAccounts(connectionString, sp.GetRequiredService<PersonalDataProtector>()));
        services.AddSingleton<IIdempotencyStore>(sp => new SqlServerIdempotencyStore(
            connectionString, sp.GetRequiredService<IdempotencyOptions>(), sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton(_ => SqlClientFactory.Instance.CreateDataSource(connectionString));
        AddOutboxStore(services, sp => new SqlServerOutboxStore(sp.GetRequiredService<DbDataSource>(), new OutboxTable()));
        services.AddSingleton(sp => new AccountActivityRecorder(
            sp.GetRequiredService<DbDataSource>(),
            new SqlServerInbox(new InboxTable(), sp.GetRequiredService<TimeProvider>())));
        services.AddSingleton<IInboxRetentionStore>(sp =>
            new SqlServerInboxRetentionStore(sp.GetRequiredService<DbDataSource>(), new InboxTable()));

        // balances survive a restart here, so the catch-up carries on instead of replaying every event
        services.AddSingleton(_ => new SqlServerAccountReadModel(connectionString));
        services.AddSingleton<IAccountSummaries>(sp => sp.GetRequiredService<SqlServerAccountReadModel>());
        services.AddSingleton<IAccountStatements>(sp => sp.GetRequiredService<SqlServerAccountReadModel>());
        services.AddSingleton<IAccountList>(sp => sp.GetRequiredService<SqlServerAccountReadModel>());
        services.AddSingleton<IProjection>(sp => sp.GetRequiredService<SqlServerAccountReadModel>());
        services.AddSingleton<IAccountPersonalDataCopy>(sp => sp.GetRequiredService<SqlServerAccountReadModel>());

        // one SchemaSetup only: AddHostedService drops a second registration of the same type
        services.AddHostedService(sp => new SchemaSetup(async cancellationToken =>
        {
            await sp.GetRequiredService<SqlServerEventStore>().CreateSchemaAsync(cancellationToken);
            await sp.GetRequiredService<SqlServerPersonalDataKeys>().CreateSchemaAsync(cancellationToken);
            await sp.GetRequiredService<SqlServerAccountReadModel>().CreateSchemaAsync(cancellationToken);
        }));
    }

    // one instance behind both: the relay reads through one and the retention service deletes through the other
    private static void AddOutboxStore(IServiceCollection services, Func<IServiceProvider, SqlOutboxStore> create)
    {
        services.AddSingleton(create);
        services.AddSingleton<IOutboxStore>(sp => sp.GetRequiredService<SqlOutboxStore>());
        services.AddSingleton<IOutboxRetentionStore>(sp => sp.GetRequiredService<SqlOutboxStore>());
    }

    private static void AddInMemorySummaries(IServiceCollection services)
    {
        services.AddSingleton<InMemoryAccountSummaries>();
        services.AddSingleton<IAccountSummaries>(sp => sp.GetRequiredService<InMemoryAccountSummaries>());
        services.AddSingleton<IAccountStatements>(sp => sp.GetRequiredService<InMemoryAccountSummaries>());
        services.AddSingleton<IAccountList>(sp => sp.GetRequiredService<InMemoryAccountSummaries>());
        services.AddSingleton<IProjection>(sp => sp.GetRequiredService<InMemoryAccountSummaries>());
        services.AddSingleton<IAccountPersonalDataCopy>(sp => sp.GetRequiredService<InMemoryAccountSummaries>());
    }

    private sealed class SchemaSetup(Func<CancellationToken, Task> createSchema) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken) => createSchema(cancellationToken);

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
