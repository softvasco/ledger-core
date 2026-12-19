using System.Net.Http.Json;
using Azure.Messaging.ServiceBus;
using LedgerCore.Api.Accounts;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using OutboxKit;

namespace LedgerCore.Api.Tests.Messaging;

/// <summary>A relay hangs mid-send, then a fresh API on the same database takes over.</summary>
public class RelayCrashTests(PostgresContainer database, ServiceBusEmulator emulator)
    : IClassFixture<PostgresContainer>, IClassFixture<ServiceBusEmulator>
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan Quiet = TimeSpan.FromSeconds(5);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_relay_that_dies_after_sending_leaves_the_message_to_go_out_again_with_the_same_id()
    {
        var account = await OpenAccountAndCrash(new HangingTransport(sendsFirst: true));

        await using var next = new Api(database.ConnectionString, emulator.ConnectionString);
        _ = next.Services;

        var received = await ReceiveFor(account, expected: 2);
        Assert.Equal(2, received.Count);
        Assert.Single(received.Select(m => m.MessageId).Distinct());
    }

    [Fact]
    public async Task A_relay_that_dies_before_sending_leaves_the_message_for_the_next_relay_to_send_once()
    {
        var account = await OpenAccountAndCrash(new HangingTransport(sendsFirst: false));

        await using var next = new Api(database.ConnectionString, emulator.ConnectionString);
        _ = next.Services;

        var received = await ReceiveFor(account, expected: 1);
        var message = Assert.Single(received);
        Assert.Equal("ledger.account.opened.v1", message.Subject);
    }

    private async Task<Guid> OpenAccountAndCrash(HangingTransport transport)
    {
        await using var dying = new Api(database.ConnectionString, emulator.ConnectionString, transport);
        using var client = dying.CreateClient();

        var response = await client.PostAsJsonAsync(
            "/accounts", new OpenAccountRequest("PT50 0002 0123 1234 5678 9015 4", "EUR"), Token);
        var account = (await response.Content.ReadFromJsonAsync<AccountOpenedResponse>(Token))!.Id;

        await transport.Hung.WaitAsync(Patience, Token);
        return account;
    }

    // completes everything it reads, so the next test starts on an empty subscription
    private async Task<List<ServiceBusReceivedMessage>> ReceiveFor(Guid account, int expected)
    {
        await using var serviceBus = new ServiceBusClient(emulator.ConnectionString);
        await using var receiver = serviceBus.CreateReceiver("ledger.events", "audit");
        var matching = new List<ServiceBusReceivedMessage>();

        while (true)
        {
            var wait = matching.Count < expected ? Patience : Quiet;
            var message = await receiver.ReceiveMessageAsync(wait, Token);
            if (message is null)
            {
                return matching;
            }

            await receiver.CompleteMessageAsync(message, Token);
            if (message.Body.ToString().Contains(account.ToString(), StringComparison.Ordinal))
            {
                matching.Add(message);
            }
        }
    }

    /// <summary>Never returns from a send, like a dead process; only shutdown gets it out.</summary>
    private sealed class HangingTransport(bool sendsFirst)
    {
        private readonly TaskCompletionSource _hung = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Hung => _hung.Task;

        private bool SendsFirst => sendsFirst;

        public IMessageTransport Around(IMessageTransport inner) => new Transport(inner, this);

        private sealed class Transport(IMessageTransport inner, HangingTransport owner) : IMessageTransport, IAsyncDisposable
        {
            public async Task SendAsync(OutboxMessage message, CancellationToken cancellationToken)
            {
                if (owner.SendsFirst)
                {
                    await inner.SendAsync(message, cancellationToken);
                }

                owner._hung.TrySetResult();
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            public async ValueTask DisposeAsync()
            {
                if (inner is IAsyncDisposable disposable)
                {
                    await disposable.DisposeAsync();
                }
            }
        }
    }

    private sealed class Api(string ledgerConnectionString, string serviceBusConnectionString, HangingTransport? hanging = null)
        : LedgerApi
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("ConnectionStrings:Ledger", ledgerConnectionString);
            builder.UseSetting("ConnectionStrings:ServiceBus", serviceBusConnectionString);
            if (hanging is null)
            {
                return;
            }

            // short, so the next relay doesn't wait the default 30 seconds for the dead one's batch
            builder.UseSetting("Outbox:ClaimDuration", "00:00:02");
            builder.ConfigureTestServices(services =>
            {
                var registered = services.Last(service => service.ServiceType == typeof(IMessageTransport));
                services.Remove(registered);
                services.AddSingleton(provider => hanging.Around((IMessageTransport)registered.ImplementationFactory!(provider)));
            });
        }
    }
}
