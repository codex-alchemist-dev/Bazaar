using System.Security.Cryptography;
using System.Text;

namespace Bazaar.Server.IssueFiler;

/// <summary>
/// The per-row digest (doc 70 section 6.2): SHA-256 over the row's fields. It is not a chain. Chaining and anchoring belong to the audit
/// log (doc 48 section 5.5a, Cdax.Tabula); each append writes the digest into an audit entry.
/// </summary>
public static class LedgerDigest
{
    /// <summary>
    /// Computes the digest. Every field is written as a length-prefixed UTF-8 string (a null becomes a one-byte marker), so two different
    /// rows cannot produce the same bytes. The time is written as UTC ticks.
    /// </summary>
    public static byte[] Compute(LedgerEntry row)
    {
        ArgumentNullException.ThrowIfNull(row);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Write(hash, row.At.UtcTicks.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Write(hash, row.Fingerprint);
        Write(hash, row.SignalKind);
        Write(hash, row.SourceId);
        Write(hash, row.Event);
        Write(hash, row.SinkId);
        Write(hash, row.Destination);
        Write(hash, row.ExternalId);
        Write(hash, row.Url);
        Write(hash, row.TemplateVersion);
        Write(hash, row.Reason);
        Write(hash, row.Actor);
        if (row.DetailHash.IsEmpty)
        {
            hash.AppendData([0]);
        }
        else
        {
            hash.AppendData([1]);
            hash.AppendData(row.DetailHash.Span);
        }

        return hash.GetHashAndReset();
    }

    private static void Write(IncrementalHash hash, string? value)
    {
        if (value is null)
        {
            hash.AppendData([0]);
            return;
        }

        var bytes = Encoding.UTF8.GetBytes(value);
        hash.AppendData([1]);
        Span<byte> length = stackalloc byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(length, bytes.Length);
        hash.AppendData(length);
        hash.AppendData(bytes);
    }
}
