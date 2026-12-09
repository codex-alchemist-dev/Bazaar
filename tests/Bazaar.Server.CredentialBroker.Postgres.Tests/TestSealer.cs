using System.Security.Cryptography;
using System.Text;
using Bazaar.Server.ColumnSeal;

namespace Bazaar.Server.CredentialBroker.Postgres.Tests;

/// <summary>An AES-GCM <see cref="IColumnSealer"/> that binds table, column, row key and scope into the authenticated data, like the real one.</summary>
internal sealed class TestSealer : IColumnSealer
{
    private static readonly byte[] _key = SHA256.HashData(Encoding.UTF8.GetBytes("test-key"));
    private static readonly Guid _keyId = Guid.Parse("00000000-0000-0000-0000-0000000000aa");

    public ValueTask<SealedColumnValue> SealAsync(ReadOnlyMemory<byte> plaintext, ColumnSealContext context, CancellationToken cancellationToken)
    {
        var nonce = RandomNumberGenerator.GetBytes(12);
        var cipher = new byte[plaintext.Length];
        var tag = new byte[16];
        using var gcm = new AesGcm(_key, 16);
        gcm.Encrypt(nonce, plaintext.Span, cipher, tag, Aad(context));
        return ValueTask.FromResult(new SealedColumnValue(cipher.Concat(tag).ToArray(), nonce, _keyId));
    }

    public ValueTask<byte[]> OpenAsync(SealedColumnValue sealedValue, ColumnSealContext context, CancellationToken cancellationToken)
    {
        var all = sealedValue.Ciphertext.ToArray();
        var cipher = all.AsSpan(0, all.Length - 16);
        var plain = new byte[cipher.Length];
        try
        {
            using var gcm = new AesGcm(_key, 16);
            gcm.Decrypt(sealedValue.Nonce.Span, cipher, all.AsSpan(all.Length - 16), plain, Aad(context));
        }
        catch (CryptographicException)
        {
            throw new ColumnSealException(ColumnSealFailure.CannotOpen, "The value cannot be opened.");
        }

        return ValueTask.FromResult(plain);
    }

    private static byte[] Aad(ColumnSealContext c) => Encoding.UTF8.GetBytes($"{c.Table}|{c.Column}|{c.RowKey}|{c.Scope}");
}
