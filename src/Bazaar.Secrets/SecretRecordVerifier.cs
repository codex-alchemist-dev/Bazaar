using System.Security.Cryptography;

namespace Bazaar.Secrets;

/// <summary>
/// Checks that a stored secret version opens under a scope's data key, without returning the value. The credential broker's
/// <c>secret-scope-key</c> rotation uses it as its test call, so the sealing format stays defined in one place (<see cref="SecretCrypto"/>).
/// </summary>
public static class SecretRecordVerifier
{
    /// <summary>True when <paramref name="record"/> authenticates and decrypts under <paramref name="dataKey"/>. The plaintext is zeroed and never returned.</summary>
    public static bool CanOpen(ReadOnlySpan<byte> dataKey, SecretRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        try
        {
            var plain = SecretCrypto.Open(
                dataKey, record.Nonce.Span, record.Ciphertext.Span, record.Tag.Span, SecretCrypto.SecretAad(record.ScopeKey, record.Name, record.Version));
            CryptographicOperations.ZeroMemory(plain);
            return true;
        }
        catch (CryptographicException)
        {
            return false;
        }
    }
}
