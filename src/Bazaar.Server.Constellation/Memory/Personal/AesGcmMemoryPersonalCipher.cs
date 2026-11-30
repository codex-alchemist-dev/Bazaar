using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Bazaar.Server.Constellation.Memory.Personal;

/// <summary>
/// AES-256-GCM over the subject's <c>person_key</c> data key (docs/design/08-memory-system.md section 9, doc 04). A fresh 12-byte
/// nonce per seal; associated data is <c>bazaar.memory.personal.v1|subject|key id|note id</c>, so a block moved to another note or
/// subject does not open. Keys are never cached: a destroyed key stops opening at once.
/// </summary>
public sealed class AesGcmMemoryPersonalCipher(IMemoryPersonKeys keys) : IMemoryPersonalCipher
{
    private const int _nonceSize = 12;
    private const int _tagSize = 16;

    /// <inheritdoc />
    public async ValueTask<PersonalBlock> SealAsync(Guid subject, string plaintext, string noteId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plaintext);
        ArgumentException.ThrowIfNullOrWhiteSpace(noteId);

        var (keyId, key) = await keys.GetOrCreateActiveAsync(subject, cancellationToken).ConfigureAwait(false);
        var data = Encoding.UTF8.GetBytes(plaintext);
        try
        {
            var nonce = RandomNumberGenerator.GetBytes(_nonceSize);
            var sealedBytes = new byte[data.Length + _tagSize];
            using (var aes = new AesGcm(key, _tagSize))
            {
                aes.Encrypt(nonce, data, sealedBytes.AsSpan(0, data.Length), sealedBytes.AsSpan(data.Length), Aad(subject, keyId, noteId));
            }

            return new PersonalBlock(subject, keyId, nonce, sealedBytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(data);
        }
    }

    /// <inheritdoc />
    public async ValueTask<string?> OpenAsync(PersonalBlock block, string noteId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(block);
        ArgumentException.ThrowIfNullOrWhiteSpace(noteId);
        if (block.Nonce.Length != _nonceSize || block.Ciphertext.Length < _tagSize)
            throw new CryptographicException("The personal block has an invalid nonce or length.");

        var key = await keys.GetAsync(block.KeyId, cancellationToken).ConfigureAwait(false);
        if (key is null)
            return null;

        var length = block.Ciphertext.Length - _tagSize;
        var plain = new byte[length];
        try
        {
            using var aes = new AesGcm(key, _tagSize);
            aes.Decrypt(block.Nonce, block.Ciphertext.AsSpan(0, length), block.Ciphertext.AsSpan(length), plain, Aad(block.Subject, block.KeyId, noteId));
            return Encoding.UTF8.GetString(plain);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    private static byte[] Aad(Guid subject, Guid keyId, string noteId) =>
        Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"bazaar.memory.personal.v1|{subject:D}|{keyId:D}|{noteId}"));
}
