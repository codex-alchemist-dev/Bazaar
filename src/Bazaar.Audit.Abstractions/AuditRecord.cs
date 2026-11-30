namespace Bazaar.Server.Security.Audit;

/// <summary>Which encoding a row's <see cref="AuditRecord.Hash"/> was computed with (<c>audit_log.hash_format</c>).</summary>
public static class AuditHashFormat
{
    /// <summary>The encoding used before the audit log moved onto Cdax.Tabula. Rows in it are never rewritten; <see cref="LegacyAuditChain"/> verifies them.</summary>
    public const int Legacy = 1;

    /// <summary>The Cdax.Tabula encoding on chain <see cref="AuditChain.Chain"/>.</summary>
    public const int Tabula = 2;
}

/// <summary>
/// One row of the audit log (doc 15 <c>audit_log</c>). Hashes are SHA-256 over the encoding named by <see cref="HashFormat"/>:
/// <see cref="AuditHashFormat.Tabula"/> (Cdax.Tabula, see <see cref="AuditChain"/>) or the documented <see cref="AuditHashFormat.Legacy"/> one.
/// </summary>
/// <param name="Seq">Position in the chain, starting at 1.</param>
/// <param name="Ts">When the row was written (UTC, microsecond precision).</param>
/// <param name="Actor">Canonical principal text of the actor.</param>
/// <param name="Kind">The registered operation kind.</param>
/// <param name="Payload">The canonical JSON payload text.</param>
/// <param name="PrevHash">Hash of the previous row, or 32 zero bytes for the first row.</param>
/// <param name="Hash">Hash of this row.</param>
/// <param name="OnBehalfOf">Principal text of the party the actor acted for, or null. Only format 2 hashes it.</param>
/// <param name="HashFormat">The encoding of <paramref name="Hash"/>; see <see cref="AuditHashFormat"/>.</param>
public sealed record AuditRecord(
    long Seq,
    DateTimeOffset Ts,
    string Actor,
    string Kind,
    string Payload,
    byte[] PrevHash,
    byte[] Hash,
    string? OnBehalfOf = null,
    int HashFormat = AuditHashFormat.Tabula);
