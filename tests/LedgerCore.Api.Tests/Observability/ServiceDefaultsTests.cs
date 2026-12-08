using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using LedgerCore.Api.Accounts;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Trace;

namespace LedgerCore.Api.Tests.Observability;

public sealed class ServiceDefaultsTests : IAsyncDisposable
{
    private readonly SpanLog _spans = new();
    private readonly LedgerApi _root = new();
    private readonly WebApplicationFactory<Program> _factory;

    public ServiceDefaultsTests() =>
        _factory = _root.WithWebHostBuilder(web =>
            web.ConfigureServices(services =>
                services.ConfigureOpenTelemetryTracerProvider(tracing => tracing.AddInMemoryExporter(_spans))));

    private const int FlushAttempts = 50;
    private static readonly TimeSpan FlushInterval = TimeSpan.FromMilliseconds(100);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Liveness_answers_healthy_without_touching_storage()
    {
        var response = await _factory.CreateClient().GetAsync("/alive", Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", await response.Content.ReadAsStringAsync(Token));
    }

    [Fact]
    public async Task A_request_is_traced_with_its_route_template()
    {
        var client = _factory.CreateClient();

        await client.PostAsJsonAsync("/accounts", new OpenAccountRequest("PT50 0002 0123 1234 5678 9015 4", "EUR"), Token);
        var spans = await SpansOnceAsync(OpenAccountRoute);

        Assert.Contains(spans, OpenAccountRoute);
    }

    [Fact]
    public async Task Ledger_spans_are_collected_next_to_the_http_ones()
    {
        var client = _factory.CreateClient();

        await client.PostAsJsonAsync("/accounts", new OpenAccountRequest("PT50 0002 0123 1234 5678 9015 4", "EUR"), Token);
        var spans = await SpansOnceAsync(span => span.Source.Name == "LedgerCore.Application");

        Assert.Contains(spans, span => span.Source.Name == "LedgerCore.Application");
    }

    [Fact]
    public async Task Health_checks_are_not_traced()
    {
        await _factory.CreateClient().GetAsync("/health", Token);
        Flush();

        Assert.DoesNotContain(_spans, span => Equals(span.GetTagItem("url.path"), "/health"));
    }

    private static bool OpenAccountRoute(Activity span) =>
        span.Kind == ActivityKind.Server && Equals(span.GetTagItem("http.route"), "/accounts/");

    // the in-memory exporter sits behind a batch processor, so force it out before asserting
    private void Flush() => _factory.Services.GetRequiredService<TracerProvider>().ForceFlush();

    // the server span ends a moment after the client has its response, so a flush can miss it
    private async Task<Activity[]> SpansOnceAsync(Func<Activity, bool> arrived)
    {
        for (var attempt = 0; attempt < FlushAttempts; attempt++)
        {
            Flush();
            if (_spans.Snapshot().Any(arrived))
            {
                break;
            }

            await Task.Delay(FlushInterval, Token);
        }

        return _spans.Snapshot();
    }

    // disposing the root also disposes the factory derived from it
    public ValueTask DisposeAsync() => _root.DisposeAsync();
}
