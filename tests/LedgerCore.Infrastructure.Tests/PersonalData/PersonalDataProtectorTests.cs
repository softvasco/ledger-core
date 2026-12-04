using System.Security.Cryptography;
using LedgerCore.Application.EventStore;
using LedgerCore.Application.PersonalData;
using LedgerCore.Domain.Accounts;
using LedgerCore.Domain.Accounts.Events;
using LedgerCore.Domain.Monetary;
using LedgerCore.Infrastructure.EventStore;
using LedgerCore.Infrastructure.EventStore.Serialization;
using LedgerCore.Infrastructure.PersonalData;

namespace LedgerCore.Infrastructure.Tests.PersonalData;

public class PersonalDataProtectorTests
{
    private const string PlainIban = "PT50000201231234567890154";

    private static readonly DateTimeOffset Now = new(2026, 12, 4, 21, 0, 0, TimeSpan.Zero);

    private readonly JsonEventSerializer _serializer = new();
    private readonly InMemoryPersonalDataKeys _keys = new();
    private readonly PersonalDataProtector _protector;

    public PersonalDataProtectorTests() => _protector = new PersonalDataProtector(_keys);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_stored_iban_is_encrypted_and_reads_back()
    {
        var (stream, opened) = Opened();

        var stored = await _protector.ProtectAsync(stream, _serializer.Serialize(opened), Token);

        Assert.DoesNotContain(PlainIban, stored.Json, StringComparison.Ordinal);
        Assert.Contains("pii:v1:", stored.Json, StringComparison.Ordinal);
        Assert.Equal(opened, await ReadAsync(stream, stored));
    }

    [Fact]
    public async Task After_the_key_is_deleted_the_event_reads_with_no_iban()
    {
        var (stream, opened) = Opened();
        var stored = await _protector.ProtectAsync(stream, _serializer.Serialize(opened), Token);

        await _keys.DeleteAsync(stream.Id, Token);

        var read = Assert.IsType<AccountOpened>(await ReadAsync(stream, stored));
        Assert.Null(read.Iban);
        Assert.Equal(opened.AccountId, read.AccountId);
        Assert.Equal(opened.Currency, read.Currency);
    }

    [Fact]
    public async Task A_forgotten_subject_cannot_get_new_personal_data_stored()
    {
        var (stream, opened) = Opened();
        await _keys.DeleteAsync(stream.Id, Token);

        await Assert.ThrowsAsync<PersonalDataForgottenException>(
            () => _protector.ProtectAsync(stream, _serializer.Serialize(opened), Token).AsTask());
    }

    [Fact]
    public async Task An_iban_moved_into_another_stream_does_not_decrypt()
    {
        var (stream, opened) = Opened();
        var stored = await _protector.ProtectAsync(stream, _serializer.Serialize(opened), Token);
        var other = StreamId.For("account", Guid.CreateVersion7());
        await _keys.GetOrCreateAsync(other.Id, Token);

        await Assert.ThrowsAnyAsync<CryptographicException>(() => ReadAsync(other, stored));
    }

    [Fact]
    public async Task An_iban_stored_before_encryption_still_reads()
    {
        var (stream, opened) = Opened();
        var plain = _serializer.Serialize(opened);

        Assert.Equal(opened, await ReadAsync(stream, plain));
    }

    [Fact]
    public async Task Events_without_personal_data_are_left_alone()
    {
        var (stream, _) = Opened();
        var deposited = _serializer.Serialize(
            new MoneyDeposited(AccountId.From(stream.Id), Money.Of(10m, Currency.Eur), Now));

        var stored = await _protector.ProtectAsync(stream, deposited, Token);

        Assert.Same(deposited, stored);
        Assert.Null(await _keys.FindAsync(stream.Id, Token));
    }

    private static (StreamId Stream, AccountOpened Opened) Opened()
    {
        var id = AccountId.From(Guid.CreateVersion7());
        return (StreamId.For("account", id.Value), new AccountOpened(id, Iban.Parse(PlainIban), Currency.Eur, Now));
    }

    private async Task<object> ReadAsync(StreamId stream, SerializedEvent stored)
    {
        var json = await _protector.UnprotectAsync(stream, stored.EventType, stored.Json, Token);
        return _serializer.Deserialize(stored.EventType, json);
    }
}
