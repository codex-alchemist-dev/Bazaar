using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Bazaar.Server.Security.Audit;

/// <summary>
/// The pre-Tabula row encoding (<see cref="AuditHashFormat.Legacy"/>), kept only so rows written before the audit log moved onto
/// Cdax.Tabula stay verifiable. It never writes: <see cref="AuditChain.Append"/> produces Tabula rows. SHA-256 over big-endian
/// seq and UTC ticks, then length-prefixed actor, kind, payload and prev_hash. This is the one documented legacy verifier; no other
/// code may carry a copy.
/// </summary>
internal static class LegacyAuditChain
{
    /// <summary>The legacy row hash.</summary>
    internal static byte[] ComputeHash(long seq, DateTimeOffset ts, string actor, string kind, string payload, byte[] prevHash)
    {
        using var stream = new MemoryStream();
        Span<byte> number = stackalloc byte[8];

        BinaryPrimitives.WriteInt64BigEndian(number, seq);
        stream.Write(number);
        BinaryPrimitives.WriteInt64BigEndian(number, ts.ToUniversalTime().UtcTicks);
        stream.Write(number);
        WriteField(stream, Encoding.UTF8.GetBytes(actor));
        WriteField(stream, Encoding.UTF8.GetBytes(kind));
        WriteField(stream, Encoding.UTF8.GetBytes(payload));
        WriteField(stream, prevHash);

        return SHA256.HashData(stream.ToArray());
    }

    private static void WriteField(MemoryStream stream, byte[] value)
    {
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, value.Length);
        stream.Write(length);
        stream.Write(value);
    }

    /// <summary>
    /// Checks a run of legacy rows that starts at <paramref name="startSeq"/> and must link to <paramref name="startPrev"/>.
    /// Returns null when the run is valid, otherwise the failing index within <paramref name="rows"/> and why.
    /// </summary>
    internal static (int Index, AuditFailure Failure)? VerifyRun(IReadOnlyList<AuditRecord> rows, int offset, int count, long startSeq, byte[] startPrev)
    {
        var prev = startPrev;
        var expected = startSeq;
        for (var i = offset; i < offset + count; i++)
        {
            var r = rows[i];
            if (r.Seq != expected)
            {
                return (i, AuditFailure.SequenceBroken);
            }

            if (!r.PrevHash.AsSpan().SequenceEqual(prev))
            {
                return (i, AuditFailure.PrevHashMismatch);
            }

            if (!r.Hash.AsSpan().SequenceEqual(ComputeHash(r.Seq, r.Ts, r.Actor, r.Kind, r.Payload, r.PrevHash)))
            {
                return (i, AuditFailure.HashMismatch);
            }

            prev = r.Hash;
            expected++;
        }

        return null;
    }
}
