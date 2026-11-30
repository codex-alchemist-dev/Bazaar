using Cdax.Tabula;

namespace Bazaar.Server.Security.Audit;

/// <summary>
/// The audit log's chain logic, on Cdax.Tabula (doc 48 section 5.5a, doc 81, doc 85). New rows are Tabula entries on the single
/// chain <see cref="Chain"/>; <see cref="Verify(IReadOnlyList{AuditRecord}, byte[]?)"/> also accepts the older rows
/// (<see cref="AuditHashFormat.Legacy"/>) through <see cref="LegacyAuditChain"/>, so a chain may mix formats. Pure: no I/O. The
/// Postgres writer (<c>PostgresAuditLog</c>) persists the result; no feature computes row hashes itself.
/// </summary>
public static class AuditChain
{
    /// <summary>The one chain every <c>audit_log</c> writer appends to.</summary>
    public static readonly ChainId Chain = new("bazaar.audit");

    /// <summary><c>prev_hash</c> of the first record in the chain.</summary>
    public static byte[] GenesisHash => ChainHasher.GenesisHash();

    /// <summary>Builds the next Tabula record after <paramref name="head"/> (null for an empty log). Seq is head.Seq + 1, or 1.</summary>
    public static AuditRecord Append(AuditRecord? head, DateTimeOffset ts, string actor, string kind, string payload, string? onBehalfOf = null)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(kind);
        ArgumentNullException.ThrowIfNull(payload);

        var seq = head is null ? 1 : head.Seq + 1;
        var prev = head is null ? GenesisHash : head.Hash;
        var hash = ChainHasher.ComputeHash(Chain, seq, ts, actor, onBehalfOf, kind, payload, prev);
        return new AuditRecord(seq, ts, actor, kind, payload, prev, hash, onBehalfOf, AuditHashFormat.Tabula);
    }

    /// <summary>Recomputes the hash a row should carry, in the encoding its <see cref="AuditRecord.HashFormat"/> names.</summary>
    public static byte[] ComputeHash(AuditRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return record.HashFormat switch
        {
            AuditHashFormat.Tabula => ComputeTabulaHash(record),
            AuditHashFormat.Legacy => LegacyAuditChain.ComputeHash(record.Seq, record.Ts, record.Actor, record.Kind, record.Payload, record.PrevHash),
            _ => throw new ArgumentOutOfRangeException(nameof(record), record.HashFormat, "Unknown audit hash format."),
        };
    }

    // Rows store the actor as text and older rows hold actors that are not canonical principal text, so the hash is computed
    // from the text form (Cdax.Tabula pins it equal to the typed form for canonical principals).
    private static byte[] ComputeTabulaHash(AuditRecord r) =>
        ChainHasher.ComputeHash(Chain, r.Seq, r.Ts, r.Actor, r.OnBehalfOf, r.Kind, r.Payload, r.PrevHash);

    /// <summary>
    /// Checks a full chain from genesis. When <paramref name="expectedHead"/> is given (the last hash from a signed export or an
    /// external anchor), a chain cut short at the tail fails even though its links hold.
    /// </summary>
    public static AuditVerification Verify(IReadOnlyList<AuditRecord> records, byte[]? expectedHead = null) =>
        VerifyFrom(records, 1, GenesisHash, expectedHead);

    /// <summary>
    /// Checks a run of rows that starts at <paramref name="startSeq"/> and links to <paramref name="startPrevHash"/>, for example
    /// the rows after a signed checkpoint. Each contiguous run of one <see cref="AuditRecord.HashFormat"/> is checked by that
    /// format's verifier (Cdax.Tabula <see cref="ChainVerifier"/> or <see cref="LegacyAuditChain"/>), and the runs must link.
    /// </summary>
    public static AuditVerification VerifyFrom(IReadOnlyList<AuditRecord> records, long startSeq, byte[] startPrevHash, byte[]? expectedHead = null)
    {
        ArgumentNullException.ThrowIfNull(records);
        ArgumentNullException.ThrowIfNull(startPrevHash);

        var prev = startPrevHash;
        var seq = startSeq;
        var i = 0;
        while (i < records.Count)
        {
            var format = records[i].HashFormat;
            var end = i;
            while (end < records.Count && records[end].HashFormat == format)
            {
                end++;
            }

            var count = end - i;
            switch (format)
            {
                case AuditHashFormat.Legacy:
                    if (LegacyAuditChain.VerifyRun(records, i, count, seq, prev) is { } bad)
                    {
                        return AuditVerification.Fail(bad.Index, records[bad.Index].Seq, bad.Failure);
                    }

                    break;
                case AuditHashFormat.Tabula:
                    for (var k = 0; k < count; k++)
                    {
                        var r = records[i + k];
                        if (r.Seq != seq + k)
                        {
                            return AuditVerification.Fail(i + k, r.Seq, AuditFailure.SequenceBroken);
                        }

                        var expectedPrev = k == 0 ? prev : records[i + k - 1].Hash;
                        if (!r.PrevHash.AsSpan().SequenceEqual(expectedPrev))
                        {
                            return AuditVerification.Fail(i + k, r.Seq, AuditFailure.PrevHashMismatch);
                        }

                        if (!r.Hash.AsSpan().SequenceEqual(ComputeTabulaHash(r)))
                        {
                            return AuditVerification.Fail(i + k, r.Seq, AuditFailure.HashMismatch);
                        }
                    }

                    break;
                default:
                    return AuditVerification.Fail(i, records[i].Seq, AuditFailure.HashMismatch);
            }

            prev = records[end - 1].Hash;
            seq = records[end - 1].Seq + 1;
            i = end;
        }

        if (expectedHead is not null && !prev.AsSpan().SequenceEqual(expectedHead))
        {
            return AuditVerification.Fail(records.Count, seq - 1, AuditFailure.HeadMismatch);
        }

        return AuditVerification.Ok(records.Count);
    }

}

/// <summary>Why <see cref="AuditChain"/> verification failed.</summary>
public enum AuditFailure
{
    /// <summary>Sequence numbers are not consecutive.</summary>
    SequenceBroken,

    /// <summary>A row's previous-hash does not match the hash before it.</summary>
    PrevHashMismatch,

    /// <summary>A row's hash does not match its contents.</summary>
    HashMismatch,

    /// <summary>The chain ends at a different head than the expected one.</summary>
    HeadMismatch,
}

/// <summary>Result of <see cref="AuditChain.Verify"/>. <see cref="FailedIndex"/> is the offending position in the input list.</summary>
public sealed record AuditVerification(bool IsValid, int Checked, int FailedIndex, long FailedSeq, AuditFailure? Failure)
{
    /// <summary>A successful result over <paramref name="checkedCount"/> rows.</summary>
    public static AuditVerification Ok(int checkedCount) => new(true, checkedCount, -1, 0, null);

    /// <summary>A failed result.</summary>
    public static AuditVerification Fail(int index, long seq, AuditFailure failure) =>
        new(false, index, index, seq, failure);
}
