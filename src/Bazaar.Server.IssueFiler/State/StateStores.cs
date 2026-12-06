namespace Bazaar.Server.IssueFiler;

/// <summary>Group projection for non-crash signals.</summary>
public interface IIssueGroupStore
{
    /// <summary>Reads a group, or null.</summary>
    ValueTask<IssueGroup?> GetAsync(string fingerprint, CancellationToken ct);

    /// <summary>Counts one occurrence atomically, creating the group on first sight, and returns the group as stored.</summary>
    ValueTask<IssueGroup> RecordOccurrenceAsync(IssueSignal signal, CancellationToken ct);

    /// <summary>Sets the status.</summary>
    ValueTask SetStatusAsync(string fingerprint, IssueGroupStatus status, CancellationToken ct);

    /// <summary>Records that a comment was posted on <paramref name="day"/>.</summary>
    ValueTask MarkCommentedAsync(string fingerprint, DateOnly day, CancellationToken ct);

    /// <summary>Lists groups whose filing was deferred, oldest first.</summary>
    ValueTask<IReadOnlyList<IssueGroup>> ListDeferredAsync(int max, CancellationToken ct);
}

/// <summary>Where groups are filed.</summary>
public interface IIssueRefStore
{
    /// <summary>Reads one reference, or null.</summary>
    ValueTask<IssueRef?> GetAsync(string fingerprint, string sinkId, string destination, CancellationToken ct);

    /// <summary>Adds or replaces a reference.</summary>
    ValueTask UpsertAsync(IssueRef reference, CancellationToken ct);

    /// <summary>Lists open references not synced since <paramref name="syncedBefore"/>, oldest first.</summary>
    ValueTask<IReadOnlyList<IssueRef>> ListDueForSyncAsync(DateTimeOffset syncedBefore, int max, CancellationToken ct);

    /// <summary>Records what a sync saw.</summary>
    ValueTask UpdateStateAsync(string fingerprint, string sinkId, string destination, bool closed, string? fixedInVersion, DateTimeOffset syncedAt, CancellationToken ct);
}

/// <summary>Items waiting for a person or a retry.</summary>
public interface IIssueHoldStore
{
    /// <summary>Creates a hold.</summary>
    ValueTask CreateAsync(IssueHold hold, CancellationToken ct);

    /// <summary>Reads a hold, or null.</summary>
    ValueTask<IssueHold?> GetAsync(Guid holdId, CancellationToken ct);

    /// <summary>Lists undecided, unexpired holds, oldest first.</summary>
    ValueTask<IReadOnlyList<IssueHold>> ListPendingAsync(DateTimeOffset now, int max, CancellationToken ct);

    /// <summary>Decides an undecided hold and deletes its body. Returns false when it was already decided or is unknown.</summary>
    ValueTask<bool> DecideAsync(Guid holdId, Cdax.Core.Principal decidedBy, HoldDecision decision, CancellationToken ct);

    /// <summary>Expires every undecided hold past its time, deleting bodies. Returns the count.</summary>
    ValueTask<int> ExpireAsync(DateTimeOffset now, CancellationToken ct);
}

/// <summary>Current consent rows.</summary>
public interface IIssueConsentStore
{
    /// <summary>Reads the consent row, or null (no row means <see cref="ConsentMode.Off"/>).</summary>
    ValueTask<IssueConsent?> GetAsync(SignalScope scope, string signalKind, string sinkId, CancellationToken ct);

    /// <summary>Sets a consent row.</summary>
    ValueTask SetAsync(IssueConsent consent, CancellationToken ct);

    /// <summary>Lists all rows.</summary>
    ValueTask<IReadOnlyList<IssueConsent>> ListAsync(CancellationToken ct);
}

/// <summary>Rate windows (doc 70 section 6.6).</summary>
public interface IIssueRateStore
{
    /// <summary>Adds one to the bucket's window when that stays at or below <paramref name="limit"/>. Returns false, changing nothing, otherwise.</summary>
    ValueTask<bool> TryTakeAsync(string bucket, DateTimeOffset windowStart, int limit, CancellationToken ct);

    /// <summary>The current count of the bucket's window.</summary>
    ValueTask<int> CountAsync(string bucket, DateTimeOffset windowStart, CancellationToken ct);

    /// <summary>Deletes windows that started before <paramref name="before"/>. Returns the count.</summary>
    ValueTask<int> PruneAsync(DateTimeOffset before, CancellationToken ct);
}
