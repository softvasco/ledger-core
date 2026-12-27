using System.Net.Http.Json;
using Azure.Messaging.ServiceBus;
using LedgerCore.Api.Accounts;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Npgsql;
using OutboxKit;

namespace LedgerCore.Api.Tests.Messaging;

public class OutboxRelayTests(PostgresContainer database, ServiceBusEmulator emulator)
    : IClassFixture<PostgresContainer>, IClassFixture<ServiceBusEmulator>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_opened_account_reaches_the_events_topic()
    {
        await using var api = new Api(database.ConnectionString, emulator.ConnectionString);
        using var client = api.CreateClient();

        var response = await client.PostAsJsonAsync("/accounts", new OpenAccountRequest("PT50 0002 0123 1234 5678 9015 4", "EUR"), Token);
        var account = (await response.Content.ReadFromJsonAsync<AccountOpenedResponse>(Token))!.Id;

        await using var serviceBus = new ServiceBusClient(emulator.ConnectionString);
        await using var receiver = serviceBus.CreateReceiver("ledger.events", "audit");
        var received = await receiver.ReceiveMessageAsync(TimeSpan.FromSeconds(30), Token);
        Assert.NotNull(received);
        Assert.Equal("ledger.account.opened.v1", received.Subject);
        Assert.Contains(account.ToString(), received.Body.ToString(), StringComparison.Ordinal);
        await receiver.CompleteMessageAsync(received, Token);
    }

    [Fact]
    public async Task The_health_report_covers_the_relay_and_its_backlog()
    {
        await using var api = new Api(database.ConnectionString, emulator.ConnectionString);
        using var client = api.CreateClient();

        var report = await api.Services.GetRequiredService<HealthCheckService>().CheckHealthAsync(Token);

        Assert.Contains("outbox-dispatcher", report.Entries.Keys);
        Assert.Equal(HealthStatus.Healthy, report.Entries["outbox-backlog"].Status);
    }

    [Fact]
    public async Task The_outbox_section_tunes_the_relay()
    {
        await using var api = new Api(database.ConnectionString, emulator.ConnectionString, new()
        {
            ["Outbox:BatchSize"] = "20",
            ["Outbox:Retry:MaxAttempts"] = "3",
            ["Outbox:Retry:MaxDelay"] = "00:00:30",
        });

        var options = api.Services.GetRequiredService<IOptions<OutboxDispatcherOptions>>().Value;

        Assert.Equal(20, options.BatchSize);
        Assert.Equal(3, options.Retry.MaxAttempts);
        Assert.Equal(TimeSpan.FromSeconds(30), options.Retry.MaxDelay);
        Assert.Equal(TimeSpan.FromSeconds(1), options.Retry.FirstDelay);
    }

    [Theory]
    [InlineData(null, 10)]
    [InlineData("1", 1)]
    public async Task Sent_messages_are_marked_ten_at_a_time_unless_the_settings_say_otherwise(string? setting, int expected)
    {
        await using var api = new Api(database.ConnectionString, emulator.ConnectionString,
            setting is null ? null : new() { ["Outbox:MarkBatchSize"] = setting });

        var options = api.Services.GetRequiredService<IOptions<OutboxDispatcherOptions>>().Value;

        Assert.Equal(expected, options.MarkBatchSize);
    }

    [Fact]
    public async Task A_sent_message_is_deleted_once_it_is_older_than_the_retention_window()
    {
        await using var api = new Api(database.ConnectionString, emulator.ConnectionString, new()
        {
            ["Outbox:Retention:RetainFor"] = "00:00:01",
            ["Outbox:Retention:Interval"] = "00:00:01",
        });
        using var client = api.CreateClient();

        var response = await client.PostAsJsonAsync("/accounts", new OpenAccountRequest("PT50 0002 0123 1234 5678 9015 4", "EUR"), Token);
        response.EnsureSuccessStatusCode();

        await using var serviceBus = new ServiceBusClient(emulator.ConnectionString);
        await using var receiver = serviceBus.CreateReceiver("ledger.events", "audit");
        var received = await receiver.ReceiveMessageAsync(TimeSpan.FromSeconds(30), Token);
        Assert.NotNull(received);
        await receiver.CompleteMessageAsync(received, Token);

        await using var dataSource = NpgsqlDataSource.Create(database.ConnectionString);
        await using var count = dataSource.CreateCommand("select count(*) from outbox_messages where id = @id");
        count.Parameters.AddWithValue("id", Guid.Parse(received.MessageId));
        var deadline = DateTime.UtcNow.AddSeconds(30);
        long left;
        do
        {
            await Task.Delay(TimeSpan.FromMilliseconds(250), Token);
            left = (long)(await count.ExecuteScalarAsync(Token))!;
        }
        while (left > 0 && DateTime.UtcNow < deadline);

        Assert.Equal(0, left);
    }

    [Fact]
    public async Task The_retention_section_tunes_the_clean_up()
    {
        await using var api = new Api(database.ConnectionString, emulator.ConnectionString, new()
        {
            ["Outbox:Retention:RetainFor"] = "3.00:00:00",
        });

        var options = api.Services.GetRequiredService<IOptions<OutboxRetentionOptions>>().Value;

        Assert.Equal(TimeSpan.FromDays(3), options.RetainFor);
    }

    [Fact]
    public async Task In_memory_there_is_no_relay()
    {
        await using var api = new Api(ledgerConnectionString: null, emulator.ConnectionString);

        Assert.Null(api.Services.GetService<IMessageTransport>());
    }

    private sealed class Api(
        string? ledgerConnectionString, string serviceBusConnectionString, Dictionary<string, string>? settings = null)
        : LedgerApi
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("ConnectionStrings:ServiceBus", serviceBusConnectionString);
            foreach (var (key, value) in settings ?? [])
            {
                builder.UseSetting(key, value);
            }

            if (ledgerConnectionString is not null)
            {
                builder.UseSetting("ConnectionStrings:Ledger", ledgerConnectionString);
            }
        }
    }
}
