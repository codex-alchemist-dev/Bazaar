using Cdax.Core;

namespace Bazaar.Server.Reimport;

/// <summary>The base of one object at export or import time (<c>reimport_snapshot_item</c>).</summary>
public sealed record SnapshotItem(
    string TargetKind, string TargetId, string TargetVersion, IReadOnlyDictionary<string, string?> Fields);

/// <summary>A recorded base (<c>reimport_snapshot</c>). Values live here, so a hand-edited file cannot forge its own base.</summary>
public sealed record ReimportSnapshot(
    Guid SnapshotId, Guid? TokenId, string SourceKind, string SourceRef,
    DateTimeOffset CreatedAt, Principal CreatedBy, DateTimeOffset? ExpiresAt,
    IReadOnlyList<SnapshotItem> Items);

/// <summary>Stores snapshot bases. A missing snapshot is a rejection, never "overwrite with ours".</summary>
public interface ISnapshotStore
{
    /// <summary>Records a snapshot.</summary>
    ValueTask PutAsync(ReimportSnapshot snapshot, CancellationToken ct);

    /// <summary>The snapshot a verified token names, or null.</summary>
    ValueTask<ReimportSnapshot?> GetByTokenAsync(Guid tokenId, CancellationToken ct);
}

/// <summary>One object's clean fields waiting to be written (<c>commit_clean_first</c> off, or a retry).</summary>
public sealed record PendingWrite(string TargetKind, string TargetId, IReadOnlyDictionary<string, string?> Fields, bool Applied = false);

/// <summary>Stores sessions, their conflicts and their pending clean writes (doc 76 section 6.3).</summary>
public interface IReimportSessionStore
{
    /// <summary>Inserts or replaces a session row.</summary>
    ValueTask SaveSessionAsync(ReimportSession session, CancellationToken ct);

    /// <summary>The session row, without its conflicts, or null.</summary>
    ValueTask<ReimportSession?> GetSessionAsync(Guid sessionId, CancellationToken ct);

    /// <summary>Inserts or replaces conflict rows (keyed by conflict id).</summary>
    ValueTask SaveConflictsAsync(IReadOnlyList<ReimportConflict> conflicts, CancellationToken ct);

    /// <summary>The sessions of <paramref name="submittedBy"/> that still wait for review (diffed or awaiting review), without their conflicts, newest first.</summary>
    ValueTask<IReadOnlyList<ReimportSession>> ListOpenAsync(Principal submittedBy, CancellationToken ct);

    /// <summary>The conflicts of a session.</summary>
    ValueTask<IReadOnlyList<ReimportConflict>> ListConflictsAsync(Guid sessionId, CancellationToken ct);

    /// <summary>One conflict, or null.</summary>
    ValueTask<ReimportConflict?> GetConflictAsync(Guid conflictId, CancellationToken ct);

    /// <summary>Replaces the pending clean writes of a session.</summary>
    ValueTask SavePendingAsync(Guid sessionId, IReadOnlyList<PendingWrite> pending, CancellationToken ct);

    /// <summary>The pending clean writes of a session.</summary>
    ValueTask<IReadOnlyList<PendingWrite>> ListPendingAsync(Guid sessionId, CancellationToken ct);
}

/// <summary>The result of verifying a round-trip token.</summary>
public sealed record TokenVerification(bool Valid, Guid? TokenId = null, string? Reason = null)
{
    /// <summary>A verified token naming <paramref name="tokenId"/>.</summary>
    public static TokenVerification Ok(Guid tokenId) => new(true, tokenId);

    /// <summary>A rejected token with an actionable <paramref name="reason"/>.</summary>
    public static TokenVerification Rejected(string reason) => new(false, null, reason);
}

/// <summary>
/// Verifies the signed round-trip token (doc 76 section 6.3). The signing key stays in the Identity Service; this port is the only
/// seam, and an implementation that cannot verify must return a rejection. No verifier bound means every token is rejected.
/// </summary>
public interface ISnapshotTokenVerifier
{
    /// <summary>Verifies <paramref name="token"/> at <paramref name="now"/>. Never throws for a bad token.</summary>
    ValueTask<TokenVerification> VerifyAsync(string token, DateTimeOffset now, CancellationToken ct);
}

/// <summary>The verdict of the content scan (doc 76 section 6.6).</summary>
public sealed record ScanVerdict(bool Clean, string? Reason = null);

/// <summary>Secret scan and sandbox checks for an incoming source. A re-imported file is untrusted input with trust <c>external</c>.</summary>
public interface IReimportContentScanner
{
    /// <summary>Scans the submission. A scanner that cannot decide returns not clean.</summary>
    ValueTask<ScanVerdict> ScanAsync(ReimportSubmission submission, CancellationToken ct);
}

/// <summary>Decides whether <c>decidedBy</c> may decide for <c>onBehalfOf</c> (doc 76 section 6.8: owner or a role the owner grants).</summary>
public interface IOnBehalfOfAuthorizer
{
    /// <summary>True when the delegation is allowed.</summary>
    ValueTask<bool> MayActForAsync(Principal decidedBy, Principal onBehalfOf, CancellationToken ct);
}

/// <summary>The operator settings the service reads (doc 76 section 6.8). Values are read per call so a change applies at once.</summary>
public interface IReimportSettings
{
    /// <summary>Clean fields commit before conflicts are decided (default true).</summary>
    bool CommitCleanFirst { get; }

    /// <summary>Session lifetime in days (default 30, at least 1).</summary>
    int SessionTtlDays { get; }

    /// <summary>On-behalf-of decisions allowed, always attributed (default true).</summary>
    bool AllowOnBehalfOf { get; }

    /// <summary>The most conflicts one session may hold (default 20000, at least 100).</summary>
    int MaxConflictsPerSession { get; }
}
