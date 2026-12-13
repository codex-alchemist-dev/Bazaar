namespace Bazaar.Server.Gc.Refs;

/// <summary>The reference kinds <c>entry_ref.ref_kind</c> accepts (docs/design/01, entry references).</summary>
public static class EntryRefKinds
{
    public const string Pr = "pr";
    public const string Task = "task";
    public const string VaultDoc = "vault_doc";
    public const string Gc = "gc";
    public const string Blob = "blob";
    public const string Decision = "decision";

    /// <summary>An owner approval request (doc 15, PROPOSED). Written only by the approval notices module.</summary>
    public const string Approval = "approval";

    /// <summary>True when <paramref name="kind"/> is one of the kinds above.</summary>
    public static bool IsKnown(string kind) => kind is Pr or Task or VaultDoc or Gc or Blob or Decision or Approval;
}

/// <summary>
/// A pointer from a GC message to a PR, task, Vault entry, GC, blob or decision. <see cref="SnapshotJson"/> is the target's
/// state at reference time and is frozen at post; live state is resolved at view time under the viewer's permissions.
/// </summary>
/// <param name="GcId">The GC the message was posted in.</param>
/// <param name="Seq">The seq of the event that carries the reference (the message's posting seq).</param>
/// <param name="RefKind">One of <see cref="EntryRefKinds"/>.</param>
/// <param name="RefId">The target's identifier within its kind.</param>
/// <param name="SnapshotJson">The frozen target state as a JSON object; <c>{}</c> when there is nothing to freeze.</param>
public sealed record EntryRef(Guid GcId, long Seq, string RefKind, string RefId, string SnapshotJson);

/// <summary>Reads and writes entry references. Rows are append-only: a reference is never edited or removed.</summary>
public interface IEntryRefStore
{
    /// <summary>
    /// Records a reference. Idempotent on <c>(gc_id, seq, ref_kind, ref_id)</c>: a repeat returns <c>false</c> and keeps the
    /// first snapshot, because snapshots are frozen at post. Returns <c>true</c> when a new row was written.
    /// </summary>
    Task<bool> InsertAsync(EntryRef entryRef, CancellationToken ct);

    /// <summary>
    /// The references carried by the event at <paramref name="seq"/> in <paramref name="gcId"/>, ordered by
    /// <c>(ref_kind, ref_id)</c>. Returns an empty list when the message has none or does not exist.
    /// </summary>
    Task<IReadOnlyList<EntryRef>> GetForMessageAsync(Guid gcId, long seq, CancellationToken ct);
}
