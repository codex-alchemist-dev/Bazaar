using System.Security.Cryptography;

namespace Bazaar.Server.Identity.Kek;

/// <summary>
/// Shared AES-256-GCM wrap for a 32-byte KEK held in memory. Each wrap has a fresh random nonce and is laid out as
/// nonce | ciphertext | tag, with the caller's associated data authenticated. Providers differ only in how the key
/// is stored on disk (see <see cref="FileKekProvider"/> and <see cref="DpapiKekProvider"/>).
/// </summary>
public abstract class AesGcmKekProvider : IKekProvider, IDisposable
{
    private const int _nonceSize = 12;
    private const int _tagSize = 16;

    private readonly byte[] _key;

    /// <summary>Takes ownership of <paramref name="key"/>; it is cleared on <see cref="Dispose"/>.</summary>
    protected AesGcmKekProvider(string kekId, byte[] key)
    {
        KekId = kekId;
        _key = key;
    }

    /// <inheritdoc />
    public string KekId { get; }

    /// <inheritdoc />
    public ValueTask<byte[]> WrapAsync(ReadOnlyMemory<byte> dek, ReadOnlyMemory<byte> associatedData, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var nonce = RandomNumberGenerator.GetBytes(_nonceSize);
        var cipher = new byte[dek.Length];
        var tag = new byte[_tagSize];
        using (var aes = new AesGcm(_key, _tagSize))
        {
            aes.Encrypt(nonce, dek.Span, cipher, tag, associatedData.Span);
        }

        var wrapped = new byte[nonce.Length + cipher.Length + tag.Length];
        nonce.CopyTo(wrapped, 0);
        cipher.CopyTo(wrapped, nonce.Length);
        tag.CopyTo(wrapped, nonce.Length + cipher.Length);
        return ValueTask.FromResult(wrapped);
    }

    /// <inheritdoc />
    public ValueTask<byte[]> UnwrapAsync(string keyId, ReadOnlyMemory<byte> wrappedDek, ReadOnlyMemory<byte> associatedData, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!string.Equals(keyId, KekId, StringComparison.Ordinal))
            throw new KekUnwrapException("The wrapped key was sealed under a KEK this provider does not hold.");

        var wrapped = wrappedDek.Span;
        if (wrapped.Length < _nonceSize + _tagSize)
            throw new KekUnwrapException("The wrapped key is too short.");

        var nonce = wrapped[.._nonceSize];
        var cipher = wrapped[_nonceSize..^_tagSize];
        var tag = wrapped[^_tagSize..];
        var plain = new byte[cipher.Length];
        try
        {
            using var aes = new AesGcm(_key, _tagSize);
            aes.Decrypt(nonce, cipher, tag, plain, associatedData.Span);
        }
        catch (CryptographicException)
        {
            Array.Clear(plain);
            throw new KekUnwrapException("The wrapped key does not authenticate under this KEK and associated data.");
        }

        return ValueTask.FromResult(plain);
    }

    /// <summary>Clears the key bytes held in memory.</summary>
    public void Dispose()
    {
        Array.Clear(_key);
        GC.SuppressFinalize(this);
    }
}
