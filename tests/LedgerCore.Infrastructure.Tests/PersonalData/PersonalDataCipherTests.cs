using System.Security.Cryptography;
using LedgerCore.Infrastructure.PersonalData;

namespace LedgerCore.Infrastructure.Tests.PersonalData;

public class PersonalDataCipherTests
{
    private const string Iban = "PT50000201231234567890154";

    private static readonly byte[] Key = RandomNumberGenerator.GetBytes(32);
    private static readonly Guid Subject = Guid.CreateVersion7();

    [Fact]
    public void A_protected_value_reads_back_with_the_same_key_and_subject()
    {
        var stored = PersonalDataCipher.Protect(Iban, Key, Subject);

        Assert.Equal(Iban, PersonalDataCipher.Unprotect(stored, Key, Subject));
    }

    [Fact]
    public void The_stored_value_does_not_contain_the_plaintext()
    {
        var stored = PersonalDataCipher.Protect(Iban, Key, Subject);

        Assert.StartsWith("pii:v1:", stored, StringComparison.Ordinal);
        Assert.DoesNotContain(Iban, stored, StringComparison.Ordinal);
        Assert.True(PersonalDataCipher.IsProtected(stored));
    }

    [Fact]
    public void The_same_value_protected_twice_is_stored_differently()
    {
        Assert.NotEqual(PersonalDataCipher.Protect(Iban, Key, Subject), PersonalDataCipher.Protect(Iban, Key, Subject));
    }

    [Fact]
    public void Another_key_cannot_read_it()
    {
        var stored = PersonalDataCipher.Protect(Iban, Key, Subject);

        Assert.ThrowsAny<CryptographicException>(() =>
            PersonalDataCipher.Unprotect(stored, RandomNumberGenerator.GetBytes(32), Subject));
    }

    [Fact]
    public void A_value_moved_to_another_subject_cannot_be_read()
    {
        var stored = PersonalDataCipher.Protect(Iban, Key, Subject);

        Assert.ThrowsAny<CryptographicException>(() => PersonalDataCipher.Unprotect(stored, Key, Guid.CreateVersion7()));
    }

    [Fact]
    public void A_changed_value_cannot_be_read()
    {
        var bytes = Convert.FromBase64String(PersonalDataCipher.Protect(Iban, Key, Subject)["pii:v1:".Length..]);
        bytes[^1] ^= 1;

        Assert.ThrowsAny<CryptographicException>(() =>
            PersonalDataCipher.Unprotect("pii:v1:" + Convert.ToBase64String(bytes), Key, Subject));
    }

    [Fact]
    public void A_plain_value_is_not_treated_as_protected()
    {
        Assert.False(PersonalDataCipher.IsProtected(Iban));
        Assert.Throws<FormatException>(() => PersonalDataCipher.Unprotect(Iban, Key, Subject));
    }
}
