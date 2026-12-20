using System.Diagnostics.Metrics;
using LedgerCore.Application.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Time.Testing;

namespace LedgerCore.Application.Tests.Diagnostics;

public sealed class LedgerMetricsTests : IDisposable
{
    private readonly ServiceProvider _services = new ServiceCollection().AddMetrics().BuildServiceProvider();

    private IMeterFactory Meters => _services.GetRequiredService<IMeterFactory>();

    [Fact]
    public void A_dead_lettered_message_is_counted_under_its_consumer_and_reason()
    {
        var metrics = new LedgerMetrics(Meters, new FakeTimeProvider());
        using var parked = new MetricCollector<long>(Meters, LedgerTelemetry.MeterName, "ledger.messages.dead_lettered");

        metrics.MessageDeadLettered("account-activity", "UnreadablePayload");

        var measurement = Assert.Single(parked.GetMeasurementSnapshot());
        Assert.Equal(1, measurement.Value);
        Assert.Equal("account-activity", measurement.Tags[LedgerMetrics.ConsumerTag]);
        Assert.Equal("UnreadablePayload", measurement.Tags[LedgerMetrics.DeadLetterReasonTag]);
    }

    public void Dispose() => _services.Dispose();
}
