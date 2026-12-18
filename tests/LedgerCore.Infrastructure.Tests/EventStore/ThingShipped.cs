using Microsoft.Extensions.Time.Testing;
using OutboxKit;

namespace LedgerCore.Infrastructure.Tests.EventStore;

internal sealed record ThingShipped(int Number);

internal static class TestOutbox
{
    public const string ThingShippedType = "test.thing.shipped.v1";

    public static readonly DateTimeOffset Now = new(2026, 12, 18, 19, 0, 0, TimeSpan.Zero);

    public static OutboxMessageFactory Factory() => new(
        new MessageTypeRegistry([MessageTypeRegistration.For<ThingShipped>(ThingShippedType)]),
        new JsonMessageSerializer(),
        new FakeTimeProvider(Now));
}
