using LedgerCore.Application.EventStore;
using LedgerCore.Infrastructure.EventStore;

namespace LedgerCore.Infrastructure.Tests.EventStore;

public class InMemoryEventStoreTests() : EventStoreContract(new InMemoryEventStore())
{
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 19, 0, 0, TimeSpan.Zero);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Messages_saved_with_an_append_are_kept_in_order()
    {
        var store = new InMemoryEventStore();
        var stream = StreamId.For("test", Guid.CreateVersion7());

        await store.AppendAsync(stream, 0, [new SomethingHappened(1, Now)], ["first", "second"], Token);

        Assert.Equal(["first", "second"], store.Messages);
    }

    [Fact]
    public async Task A_conflicting_append_keeps_none_of_its_messages()
    {
        var store = new InMemoryEventStore();
        var stream = StreamId.For("test", Guid.CreateVersion7());
        await store.AppendAsync(stream, 0, [new SomethingHappened(1, Now)], Token);

        await Assert.ThrowsAsync<ConcurrencyConflictException>(
            () => store.AppendAsync(stream, 0, [new SomethingHappened(2, Now)], ["lost"], Token));

        Assert.Empty(store.Messages);
    }
}
