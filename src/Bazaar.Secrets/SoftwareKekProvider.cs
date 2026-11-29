using System.Security.Cryptography;
using Bazaar.Server.Identity.Kek;

namespace Bazaar.Secrets;

/// <summary>
/// A KEK held in process memory, supplied by host configuration (a file or environment reference resolved at
/// bootstrap). It is the reference provider behind <see cref="IKekProvider"/>, the one KEK contract (doc 40, round 41).
/// DPAPI and OpenBao providers plug into the same interface when their custody questions are settled (docs 14 and 33).
/// </summary>
public sealed class SoftwareKekProvider : IKekProvider, IDisposable
{
    private const int _keyBytes = 32;
    private readonly byte[] _key;

    public SoftwareKekProvider(string keyId, ReadOnlySpan<byte> dek)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(keyId);
        if (dek.Length != _keyBytes)
        {
            throw new ArgumentException("A KEK must be exactly 32 bytes.", nameof(dek));
        }

        KekId = keyId;
        _key = dek.ToArray();
    }

    /// <inheritdoc />
    public string KekId { get; }

    /// <inheritdoc />
    public ValueTask<byte[]> WrapAsync(ReadOnlyMemory<byte> dek, ReadOnlyMemory<byte> associatedData, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var blob = SecretCrypto.Seal(_key, dek.Span, associatedData.Span);
        return ValueTask.FromResult(SecretCrypto.Pack(blob));
    }

    /// <inheritdoc />
    public ValueTask<byte[]> UnwrapAsync(string keyId, ReadOnlyMemory<byte> wrappedDek, ReadOnlyMemory<byte> associatedData, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!string.Equals(keyId, KekId, StringComparison.Ordinal))
        {
            throw new KekUnwrapException("The wrapped key was sealed under a KEK this provider does not hold.");
        }

        var span = wrappedDek.Span;
        if (span.Length < SecretCrypto.NonceBytes + SecretCrypto.TagBytes)
        {
            throw new KekUnwrapException("The wrapped key is too short to be valid.");
        }

        var nonce = span[..SecretCrypto.NonceBytes];
        var body = span[SecretCrypto.NonceBytes..^SecretCrypto.TagBytes];
        var tag = span[^SecretCrypto.TagBytes..];
        try
        {
            return ValueTask.FromResult(SecretCrypto.Open(_key, nonce, body, tag, associatedData.Span));
        }
        catch (CryptographicException ex)
        {
            throw new KekUnwrapException("The wrapped key does not authenticate under this KEK and associated data.", ex);
        }
    }

    public void Dispose() => CryptographicOperations.ZeroMemory(_key);
}
