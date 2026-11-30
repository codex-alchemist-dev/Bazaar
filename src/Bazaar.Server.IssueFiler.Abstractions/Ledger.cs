namespace Bazaar.Server.IssueFiler;

/// <summary>The decision events the ledger records (doc 70 section 6.2). The text form is the stored <c>event</c> value.</summary>
public static class LedgerEvents
{
    /// <summary>A signal was accepted.</summary>
    public const string Received = "received";

    /// <summary>An item was held.</summary>
    public const string Held = "held";

    /// <summary>A signal was refused.</summary>
    public const string Refused = "refused";

    /// <summary>An issue was created.</summary>
    public const string Filed = "filed";

    /// <summary>A comment was added.</summary>
    public const string Commented = "commented";

    /// <summary>An issue was reopened.</summary>
    public const string Reopened = "reopened";

    /// <summary>A close was seen at the sink.</summary>
    public const string ClosedSeen = "closed_seen";

    /// <summary>A deletion was seen at the sink.</summary>
    public const string DeletedSeen = "deleted_seen";

    /// <summary>An existing issue was adopted by marker.</summary>
    public const string DedupedExisting = "deduped_existing";

    /// <summary>An action was deferred by a rate limit.</summary>
    public const string Deferred = "deferred";

    /// <summary>Consent changed.</summary>
    public const string ConsentChanged = "consent_changed";

    /// <summary>A sink call failed.</summary>
    public const string SyncFailed = "sync_failed";

    /// <summary>All event names.</summary>
    public static IReadOnlyList<string> All { get; } =
    [
        Received, Held, Refused, Filed, Commented, Reopened, ClosedSeen, DeletedSeen, DedupedExisting, Deferred, ConsentChanged, SyncFailed,
    ];
}

/// <summary>One ledger row. The redacted body is not stored, only its hash.</summary>
/// <param name="Seq">Position in the chain.</param>
/// <param name="At">When the decision was made (UTC).</param>
/// <param name="Fingerprint">The group fingerprint.</param>
/// <param name="SignalKind">The signal kind.</param>
/// <param name="SourceId">The source component id.</param>
/// <param name="Event">One of <see cref="LedgerEvents"/>.</param>
/// <param name="SinkId">The sink, when one was involved.</param>
/// <param name="Destination">The destination, when one was involved.</param>
/// <param name="ExternalId">The external reference.</param>
/// <param name="Url">A link.</param>
/// <param name="TemplateVersion">The template version used.</param>
/// <param name="Reason">A machine reason code.</param>
/// <param name="Actor">Canonical <c>Principal</c> text.</param>
/// <param name="DetailHash">SHA-256 of the exact redacted body sent.</param>
/// <param name="PrevHash">The previous row's hash.</param>
/// <param name="RowHash">This row's hash.</param>
public sealed record LedgerEntry(
    long Seq,
    DateTimeOffset At,
    string Fingerprint,
    string SignalKind,
    string SourceId,
    string Event,
    string? SinkId,
    string? Destination,
    string? ExternalId,
    string? Url,
    string? TemplateVersion,
    string? Reason,
    string Actor,
    ReadOnlyMemory<byte> DetailHash,
    ReadOnlyMemory<byte> PrevHash,
    ReadOnlyMemory<byte> RowHash);

/// <summary>A ledger filter. Null fields match everything.</summary>
/// <param name="Fingerprint">Only this fingerprint.</param>
/// <param name="Event">Only this event.</param>
/// <param name="AfterSeq">Only rows after this sequence number.</param>
/// <param name="Limit">At most this many rows.</param>
public sealed record LedgerQuery(string? Fingerprint = null, string? Event = null, long AfterSeq = 0, int Limit = 200);

/// <summary>A chain proof for one row.</summary>
/// <param name="Seq">The row proved.</param>
/// <param name="RowHash">Its hash.</param>
/// <param name="HeadSeq">The chain head position.</param>
/// <param name="HeadHash">The chain head hash.</param>
public sealed record LedgerProof(long Seq, ReadOnlyMemory<byte> RowHash, long HeadSeq, ReadOnlyMemory<byte> HeadHash);
