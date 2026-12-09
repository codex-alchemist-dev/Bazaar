using System.Security.Cryptography;
using System.Text;
using Bazaar.Server.Components.Backup.Recovery;

namespace Bazaar.Server.OwnerRecovery;

/// <summary>A share opened from its envelope, with what a combine needs.</summary>
public sealed record OpenedShare(RecoveryShare Share, int Threshold, byte[] KeyCheck);

/// <summary>
/// The sealed file one backup owner holds (doc 48 section 7a, PROPOSED). Layout: <c>"BZRS" | version 1 | salt 16 | nonce 12 | tag 16 | ciphertext</c>;
/// the plaintext is <c>index | threshold | key check (32) | share bytes</c>. The key is PBKDF2-HMAC-SHA256 of the backup owner's own passphrase;
/// the header and the owner id are associated data, so an envelope cannot be handed to another owner unnoticed.
/// </summary>
public static class ShareEnvelope
{
    private static readonly byte[] _magic = "BZRS"u8.ToArray();
    private const int _header = 4 + 1 + 16;
    private const int _nonceSize = 12;
    private const int _tagSize = 16;
    private const int _checkSize = 32;

    /// <summary>Seals one share for one backup owner.</summary>
    public static byte[] Seal(RecoveryShare share, int threshold, ReadOnlySpan<byte> keyCheck, string backupOwnerId, string passphrase, KdfOptions kdf)
    {
        ArgumentNullException.ThrowIfNull(share);
        ArgumentException.ThrowIfNullOrWhiteSpace(backupOwnerId);
        ArgumentException.ThrowIfNullOrEmpty(passphrase);
        ArgumentNullException.ThrowIfNull(kdf);
        if (keyCheck.Length != _checkSize)
        {
            throw new ArgumentException("The key check must be 32 bytes.", nameof(keyCheck));
        }

        var plain = new byte[2 + _checkSize + share.Value.Length];
        plain[0] = share.Index;
        plain[1] = (byte)threshold;
        keyCheck.CopyTo(plain.AsSpan(2));
        share.Value.CopyTo(plain, 2 + _checkSize);

        var output = new byte[_header + 4 + _nonceSize + _tagSize + plain.Length];
        _magic.CopyTo(output, 0);
        output[4] = 1;
        RandomNumberGenerator.Fill(output.AsSpan(5, 16));
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(output.AsSpan(_header, 4), kdf.Iterations);
        var nonce = output.AsSpan(_header + 4, _nonceSize);
        RandomNumberGenerator.Fill(nonce);
        var tag = output.AsSpan(_header + 4 + _nonceSize, _tagSize);
        var cipher = output.AsSpan(_header + 4 + _nonceSize + _tagSize);
        var key = Derive(passphrase, output.AsSpan(5, 16), kdf.Iterations);
        try
        {
            using var aes = new AesGcm(key, _tagSize);
            aes.Encrypt(nonce, plain, cipher, tag, Aad(output.AsSpan(0, _header + 4), backupOwnerId));
            return output;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    /// <summary>Opens an envelope. A wrong passphrase, a wrong owner id or any alteration fails.</summary>
    /// <exception cref="CryptographicException">The envelope cannot be authenticated or is malformed.</exception>
    public static OpenedShare Open(byte[] envelope, string backupOwnerId, string passphrase)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        ArgumentException.ThrowIfNullOrWhiteSpace(backupOwnerId);
        ArgumentException.ThrowIfNullOrEmpty(passphrase);
        var fixedLen = _header + 4 + _nonceSize + _tagSize;
        if (envelope.Length < fixedLen + 2 + _checkSize + 1 || !envelope.AsSpan(0, 4).SequenceEqual(_magic) || envelope[4] != 1)
        {
            throw new CryptographicException("Not a share envelope.");
        }

        var iterations = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(envelope.AsSpan(_header, 4));
        if (iterations < KdfOptions.MinimumIterations || iterations > KdfOptions.MaximumIterations)
        {
            throw new CryptographicException("Share envelope KDF cost is out of range.");
        }

        var plain = new byte[envelope.Length - fixedLen];
        var key = Derive(passphrase, envelope.AsSpan(5, 16), iterations);
        try
        {
            using var aes = new AesGcm(key, _tagSize);
            aes.Decrypt(
                envelope.AsSpan(_header + 4, _nonceSize),
                envelope.AsSpan(fixedLen),
                envelope.AsSpan(_header + 4 + _nonceSize, _tagSize),
                plain,
                Aad(envelope.AsSpan(0, _header + 4), backupOwnerId));
            return new OpenedShare(
                new RecoveryShare(plain[0], plain[(2 + _checkSize)..]),
                plain[1],
                plain[2..(2 + _checkSize)]);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    private static byte[] Aad(ReadOnlySpan<byte> header, string ownerId)
    {
        var owner = Encoding.UTF8.GetBytes(ownerId);
        var aad = new byte[header.Length + owner.Length];
        header.CopyTo(aad);
        owner.CopyTo(aad, header.Length);
        return aad;
    }

    private static byte[] Derive(string passphrase, ReadOnlySpan<byte> salt, int iterations)
    {
        var pw = Encoding.UTF8.GetBytes(passphrase);
        try
        {
            return Rfc2898DeriveBytes.Pbkdf2(pw, salt, iterations, HashAlgorithmName.SHA256, 32);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pw);
        }
    }
}
