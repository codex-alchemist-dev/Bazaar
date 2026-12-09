using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Bazaar.Server.Identity.Kek;

/// <summary>
/// The layout of a value sealed under the host KEK with its KEK id in front: a 2-byte big-endian id length, the KEK id (UTF-8), then the
/// provider's wrapped bytes. <c>KekKeySealer</c> (signing keys) writes it and the re-wrap store of <c>identity_asymmetric_key</c> reads
/// it, so a key sealed under a retained generation can be moved to the active one (doc 14, "Retired generation cleanup and the re-wrap pass").
/// </summary>
public static class KekSealedValue
{
    /// <summary>Builds the sealed value for <paramref name="kekId"/> and the provider's <paramref name="wrapped"/> bytes.</summary>
    /// <exception cref="CryptographicException">The KEK id is empty or longer than 65535 bytes.</exception>
    public static byte[] Compose(string kekId, ReadOnlySpan<byte> wrapped)
    {
        ArgumentNullException.ThrowIfNull(kekId);
        var id = Encoding.UTF8.GetBytes(kekId);
        if (id.Length is 0 or > ushort.MaxValue)
        {
            throw new CryptographicException("The KEK id is empty or too long.");
        }

        var output = new byte[2 + id.Length + wrapped.Length];
        BinaryPrimitives.WriteUInt16BigEndian(output, (ushort)id.Length);
        id.CopyTo(output, 2);
        wrapped.CopyTo(output.AsSpan(2 + id.Length));
        return output;
    }

    /// <summary>Splits a sealed value into its KEK id and wrapped bytes. False when it is too short or malformed.</summary>
    public static bool TryParse(ReadOnlyMemory<byte> sealedValue, out string kekId, out ReadOnlyMemory<byte> wrapped)
    {
        kekId = string.Empty;
        wrapped = default;
        var span = sealedValue.Span;
        if (span.Length < 3)
        {
            return false;
        }

        var idLength = BinaryPrimitives.ReadUInt16BigEndian(span);
        if (idLength == 0 || span.Length < 2 + idLength)
        {
            return false;
        }

        kekId = Encoding.UTF8.GetString(span.Slice(2, idLength));
        wrapped = sealedValue[(2 + idLength)..];
        return true;
    }
}
