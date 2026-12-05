using System.Security.Cryptography;
using System.Text;

namespace LedgerCore.Infrastructure.PersonalData;

/// <summary>
/// AES-GCM for one personal data value, stored as text: "pii:v1:" and base64 of nonce, ciphertext and tag.
/// </summary>
public static class PersonalDataCipher
{
    private const string Prefix = "pii:v1:";
    private const int NonceSize = 12;
    private const int TagSize = 16;

    public static bool IsProtected(string value) =>
        value is not null && value.StartsWith(Prefix, StringComparison.Ordinal);

    public static string Protect(string plaintext, byte[] key, Guid subjectId)
    {
        ArgumentNullException.ThrowIfNull(plaintext);
        ArgumentNullException.ThrowIfNull(key);

        var plain = Encoding.UTF8.GetBytes(plaintext);
        var sealedValue = new byte[NonceSize + plain.Length + TagSize];
        var nonce = sealedValue.AsSpan(0, NonceSize);
        var cipher = sealedValue.AsSpan(NonceSize, plain.Length);
        var tag = sealedValue.AsSpan(NonceSize + plain.Length);

        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(key, TagSize);
        aes.Encrypt(nonce, plain, cipher, tag, AssociatedData(subjectId));

        return Prefix + Convert.ToBase64String(sealedValue);
    }

    /// <summary>Reads a value written by Protect.</summary>
    /// <exception cref="CryptographicException">Wrong key, wrong subject or a changed value.</exception>
    public static string Unprotect(string protectedValue, byte[] key, Guid subjectId)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (!IsProtected(protectedValue))
        {
            throw new FormatException("The value is not protected personal data.");
        }

        var sealedValue = Convert.FromBase64String(protectedValue[Prefix.Length..]);
        if (sealedValue.Length < NonceSize + TagSize)
        {
            throw new FormatException("The protected value is too short.");
        }

        var cipherLength = sealedValue.Length - NonceSize - TagSize;
        var plain = new byte[cipherLength];
        using var aes = new AesGcm(key, TagSize);
        aes.Decrypt(
            sealedValue.AsSpan(0, NonceSize),
            sealedValue.AsSpan(NonceSize, cipherLength),
            sealedValue.AsSpan(NonceSize + cipherLength),
            plain,
            AssociatedData(subjectId));

        return Encoding.UTF8.GetString(plain);
    }

    // binds the value to its subject, so a value copied into another subject's event won't decrypt
    private static byte[] AssociatedData(Guid subjectId) => subjectId.ToByteArray();
}
