using LedgerCore.Application.Accounts;
using LedgerCore.Application.EventStore;
using LedgerCore.Application.PersonalData;
using LedgerCore.Application.Snapshots;
using LedgerCore.Domain.Accounts;
using LedgerCore.Domain.Monetary;
using LedgerCore.Infrastructure.Accounts;
using LedgerCore.Infrastructure.EventStore;
using LedgerCore.Infrastructure.PersonalData;
using LedgerCore.Infrastructure.Snapshots;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace LedgerCore.Infrastructure.Tests.PersonalData;

public class ForgetPersonalDataTests
{
    private static readonly Iban SomeIban = Iban.Parse("PT50 0002 0123 1234 5678 9015 4");

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 4, 21, 0, 0, TimeSpan.Zero));
    private readonly InMemoryEventStore _events = new();
    private readonly InMemoryPersonalDataKeys _keys = new();
    private readonly InMemoryAccountSummaries _summaries = new();
    private readonly AccountRepository _accounts;
    private readonly ForgetPersonalDataHandler _handler;

    public ForgetPersonalDataTests()
    {
        _accounts = new AccountRepository(
            _events,
            new InMemorySnapshotStore<AccountSnapshot>(),
            SnapshotPolicy.Default,
            NullLogger<AccountRepository>.Instance);
        _handler = new ForgetPersonalDataHandler(_accounts, _keys, [_summaries]);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Forgetting_deletes_the_key_and_the_read_model_copy()
    {
        var id = await OpenAsync();
        await _keys.GetOrCreateAsync(id.Value, Token);

        var result = await _handler.HandleAsync(new ForgetPersonalData(id), Token);

        Assert.True(result.IsSuccess);
        Assert.Null(await _keys.FindAsync(id.Value, Token));
        var summary = await _summaries.GetAsync(id, Token);
        Assert.NotNull(summary);
        Assert.Null(summary.Iban);
        Assert.Equal(Money.Zero(Currency.Eur), summary.Balance);
    }

    [Fact]
    public async Task Forgetting_twice_is_fine()
    {
        var id = await OpenAsync();

        await _handler.HandleAsync(new ForgetPersonalData(id), Token);
        var again = await _handler.HandleAsync(new ForgetPersonalData(id), Token);

        Assert.True(again.IsSuccess);
    }

    [Fact]
    public async Task An_unknown_account_is_not_found()
    {
        var result = await _handler.HandleAsync(new ForgetPersonalData(AccountId.New(_clock)), Token);

        Assert.False(result.IsSuccess);
        Assert.Equal(AccountErrors.NotFoundCode, result.Error.Code);
    }

    private async Task<AccountId> OpenAsync()
    {
        var account = Account.Open(AccountId.New(_clock), SomeIban, Currency.Eur, _clock);
        await _accounts.SaveAsync(account, Token);
        await foreach (var recorded in _events.ReadAllAsync(cancellationToken: Token))
        {
            await _summaries.ApplyAsync(recorded, Token);
        }

        return account.Id;
    }
}
