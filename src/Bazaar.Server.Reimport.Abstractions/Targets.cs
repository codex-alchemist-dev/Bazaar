using Cdax.Core;

namespace Bazaar.Server.Reimport;

/// <summary>How a target accepts a re-import write (doc 76 section 6.4).</summary>
public enum TargetWriteMode
{
    /// <summary>The object is changed in place and the target keeps its own version history (Kanban task, settings).</summary>
    InPlaceVersioned,

    /// <summary>The target is a log. Nothing is edited or deleted; every write is a new entry (GC messages, doc 76 section 11).</summary>
    AppendOnly,

    /// <summary>The target is Markdown in git. Writes are merges through the vault writer (doc 18, doc 76 section 6.5).</summary>
    GitMerge,
}

/// <summary>The resolution a human may pick for a conflict (doc 76 section 6.2).</summary>
public enum ConflictChoice
{
    /// <summary>Apply the incoming value. On an append-only target this appends theirs as a new entry and never overwrites.</summary>
    TakeTheirs,

    /// <summary>Leave the current value as it is.</summary>
    KeepOurs,

    /// <summary>Apply a value the human typed.</summary>
    ManualValue,
}

/// <summary>Who a write is attributed to in the target's own history: the analogue of Resibo's <c>-via-reimport</c> actor tag (doc 76 section 6.9).</summary>
public sealed record ReimportAttribution(Guid SessionId)
{
    /// <summary>The <c>via</c> value written to the target's history, <c>reimport:&lt;session&gt;</c>.</summary>
    public string Via => "reimport:" + SessionId.ToString("D");
}

/// <summary>The outcome of a target write. Refusals are data: a gate or floor refusal is shown to the human and never forced.</summary>
public sealed record WriteResult(bool Ok, string? NewVersion = null, string? ErrorCode = null, string? ErrorDetail = null)
{
    /// <summary>A successful write that produced <paramref name="newVersion"/>.</summary>
    public static WriteResult Written(string? newVersion = null) => new(true, newVersion);

    /// <summary>A refused write with a stable <paramref name="code"/>.</summary>
    public static WriteResult Refused(string code, string? detail = null) => new(false, null, code, detail);
}

/// <summary>One kind of re-importable object (doc 76 section 6.4). The service never writes a target any other way.</summary>
public interface IReimportTarget
{
    /// <summary>The target kind, for example <c>kanban_task</c>, <c>setting</c>, <c>vault_file</c> or <c>gc_message</c>.</summary>
    string Kind { get; }

    /// <summary>How writes land. See <see cref="TargetWriteMode"/>.</summary>
    TargetWriteMode Mode { get; }

    /// <summary>The projection that brings base, ours and theirs into one representation before comparing.</summary>
    IFieldProjection Projection { get; }

    /// <summary>
    /// The choices a human may make on a conflict of this kind. An append-only target never offers <see cref="ConflictChoice.ManualValue"/>
    /// and its <see cref="ConflictChoice.TakeTheirs"/> appends a new entry (doc 76 section 11 rule 2).
    /// </summary>
    IReadOnlySet<ConflictChoice> ConflictChoices { get; }

    /// <summary>False when the object is read-only, for example an erasure tombstone (doc 76 section 11 rule 9). Nothing is diffed or written then.</summary>
    ValueTask<bool> IsWritableAsync(string targetId, CancellationToken ct);

    /// <summary>The current field values of the object, unprojected.</summary>
    ValueTask<IReadOnlyDictionary<string, string?>> ReadOursAsync(string targetId, CancellationToken ct);

    /// <summary>Writes <paramref name="fields"/> as <paramref name="actor"/>, attributed through <paramref name="attribution"/>.</summary>
    ValueTask<WriteResult> ApplyAsync(
        string targetId, IReadOnlyDictionary<string, string?> fields,
        Principal actor, ReimportAttribution attribution, CancellationToken ct);
}
