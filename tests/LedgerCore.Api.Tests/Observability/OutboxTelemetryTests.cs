using System.Diagnostics;
using System.Net.Http.Json;
using LedgerCore.Api.Accounts;
using LedgerCore.Api.Tests.Messaging;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace LedgerCore.Api.Tests.Observability;

// every API in the process has a meter with the same name, and OpenTelemetry drops the gauge for all of them when one stops
[CollectionDefinition(nameof(OneApiAtATime), DisableParallelization = true)]
public sealed class OneApiAtATime;

[Collection(nameof(OneApiAtATime))]
public class OutboxTelemetryTests(PostgresContainer database, ServiceBusEmulator emulator)
    : IClassFixture<PostgresContainer>, IClassFixture<ServiceBusEmulator>
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(250);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_message_the_relay_cannot_send_shows_up_as_pending_and_getting_older()
    {
        var metrics = new List<MetricSnapshot>();
        await using var api = new Api(
            database.ConnectionString,
            emulator.ConnectionString,
            services => services.ConfigureOpenTelemetryMeterProvider(meters => meters.AddInMemoryExporter(metrics)),
            new()
            {
                ["Messaging:Topic"] = "no-such-topic",
                ["Outbox:Backlog:Interval"] = "00:00:01",
            });
        using var client = api.CreateClient();

        await OpenAccount(client);

        var meters = api.Services.GetRequiredService<MeterProvider>();
        var deadline = DateTimeOffset.UtcNow + Patience;
        double? age;
        do
        {
            await Task.Delay(PollInterval, Token);
            metrics.Clear();
            meters.ForceFlush();
            age = Last(metrics, "outbox.messages.oldest_pending.age")?.GetGaugeLastValueDouble();
        }
        while (age is null or <= 0 && DateTimeOffset.UtcNow < deadline);

        Assert.True(age > 0, $"The oldest pending message should have an age, got {age}.");
        Assert.True(Last(metrics, "outbox.messages.pending")?.GetGaugeLastValueLong() >= 1);
    }

    [Fact]
    public async Task One_trace_runs_from_the_request_through_the_relay_to_the_consumer()
    {
        var spans = new SpanLog();
        await using var api = new Api(
            database.ConnectionString,
            emulator.ConnectionString,
            services => services.ConfigureOpenTelemetryTracerProvider(tracing => tracing.AddInMemoryExporter(spans)));
        using var client = api.CreateClient();

        using var request = new HttpRequestMessage(HttpMethod.Post, "/accounts")
        {
            Content = JsonContent.Create(new OpenAccountRequest("PT50 0002 0123 1234 5678 9015 4", "EUR")),
        };
        var trace = ActivityTraceId.CreateRandom();
        request.Headers.Add("traceparent", $"00-{trace}-{ActivitySpanId.CreateRandom()}-01");
        (await client.SendAsync(request, Token)).EnsureSuccessStatusCode();

        var tracer = api.Services.GetRequiredService<TracerProvider>();
        var deadline = DateTimeOffset.UtcNow + Patience;
        Activity? process;
        do
        {
            await Task.Delay(PollInterval, Token);
            tracer.ForceFlush();
            process = Find("process ledger.account.opened.v1");
        }
        while (process is null && DateTimeOffset.UtcNow < deadline);

        // the consumer hangs off the send, and the send off the command that saved the message
        Assert.NotNull(process);
        var send = Find("send ledger.account.opened.v1");
        Assert.NotNull(send);
        Assert.Equal(send.SpanId, process.ParentSpanId);
        Assert.Equal(Find("OpenAccount")?.SpanId, send.ParentSpanId);

        Activity? Find(string name) =>
            spans.Snapshot().FirstOrDefault(span => span.TraceId == trace && span.DisplayName == name);
    }

    private static MetricPoint? Last(IEnumerable<MetricSnapshot> metrics, string name) =>
        metrics.LastOrDefault(metric => metric.Name == name)?.MetricPoints.Cast<MetricPoint?>().LastOrDefault();

    private static async Task OpenAccount(HttpClient client)
    {
        var response = await client.PostAsJsonAsync(
            "/accounts", new OpenAccountRequest("PT50 0002 0123 1234 5678 9015 4", "EUR"), Token);
        response.EnsureSuccessStatusCode();
    }

    private sealed class Api(
        string ledgerConnectionString,
        string serviceBusConnectionString,
        Action<IServiceCollection> configure,
        Dictionary<string, string>? settings = null)
        : LedgerApi
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("ConnectionStrings:Ledger", ledgerConnectionString);
            builder.UseSetting("ConnectionStrings:ServiceBus", serviceBusConnectionString);
            foreach (var (key, value) in settings ?? [])
            {
                builder.UseSetting(key, value);
            }

            builder.ConfigureServices(configure);
        }
    }
}
