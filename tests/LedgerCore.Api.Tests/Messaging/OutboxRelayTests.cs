using System.Net.Http.Json;
using Azure.Messaging.ServiceBus;
using LedgerCore.Api.Accounts;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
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
    public async Task In_memory_there_is_no_relay()
    {
        await using var api = new Api(ledgerConnectionString: null, emulator.ConnectionString);

        Assert.Null(api.Services.GetService<IMessageTransport>());
    }

    private sealed class Api(string? ledgerConnectionString, string serviceBusConnectionString) : LedgerApi
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("ConnectionStrings:ServiceBus", serviceBusConnectionString);
            if (ledgerConnectionString is not null)
            {
                builder.UseSetting("ConnectionStrings:Ledger", ledgerConnectionString);
            }
        }
    }
}
