using LedgerCore.Application.EventStore;
using LedgerCore.Domain.Accounts;
using LedgerCore.Domain.Accounts.Events;
using LedgerCore.Domain.Monetary;
using LedgerCore.Infrastructure.EventStore.Serialization;
using LedgerCore.Infrastructure.PersonalData;

namespace LedgerCore.Infrastructure.Tests.PersonalData;

/// <summary>What a database event store does with the IBAN in AccountOpened.</summary>
public abstract class PersonalDataInEventsContract : IAsyncLifetime
{
    private const string PlainIban = "PT50000201231234567890154";

    private static readonly DateTimeOffset Now = new(2026, 12, 4, 21, 0, 0, TimeSpan.Zero);

    protected static CancellationToken Token => TestContext.Current.CancellationToken;

    protected InMemoryPersonalDataKeys Keys { get; } = new();

    protected IEventStore Store { get; private set; } = null!;

    // a database of its own, since read all would meet other tests' events it can't deserialize
    public async ValueTask InitializeAsync() =>
        Store = await CreateStoreAsync(new JsonEventSerializer(), new PersonalDataProtector(Keys));

    public ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task The_iban_is_stored_encrypted_and_read_back_in_plain()
    {
        var (stream, opened) = await OpenAsync();

        Assert.DoesNotContain(PlainIban, await ReadStoredJsonAsync(stream), StringComparison.Ordinal);
        Assert.Equal(opened, (await Store.ReadStreamAsync(stream, cancellationToken: Token).SingleAsync(Token)).Event);
    }

    [Fact]
    public async Task A_forgotten_account_replays_with_its_balance_and_no_iban()
    {
        var (stream, opened) = await OpenAsync();
        await Store.AppendAsync(stream, 1, [new MoneyDeposited(opened.AccountId, Money.Of(40m, Currency.Eur), Now)], Token);

        await Keys.DeleteAsync(stream.Id, Token);

        var events = await Store.ReadStreamAsync(stream, cancellationToken: Token).Select(e => e.Event).ToListAsync(Token);
        var account = Account.FromHistory(events);
        Assert.Null(account.Iban);
        Assert.Equal(Money.Of(40m, Currency.Eur), account.Balance);
    }

    [Fact]
    public async Task Read_all_also_hides_a_forgotten_iban()
    {
        var (stream, _) = await OpenAsync();
        await Keys.DeleteAsync(stream.Id, Token);

        var read = await Store.ReadAllAsync(cancellationToken: Token)
            .Where(e => e.StreamId == stream)
            .SingleAsync(Token);

        Assert.Null(Assert.IsType<AccountOpened>(read.Event).Iban);
    }

    protected abstract Task<IEventStore> CreateStoreAsync(JsonEventSerializer serializer, PersonalDataProtector personalData);

    protected abstract Task<string> ReadStoredJsonAsync(StreamId stream);

    private async Task<(StreamId Stream, AccountOpened Opened)> OpenAsync()
    {
        var id = AccountId.From(Guid.CreateVersion7());
        var stream = StreamId.For("account", id.Value);
        var opened = new AccountOpened(id, Iban.Parse(PlainIban), Currency.Eur, Now);
        await Store.AppendAsync(stream, 0, [opened], Token);
        return (stream, opened);
    }
}
