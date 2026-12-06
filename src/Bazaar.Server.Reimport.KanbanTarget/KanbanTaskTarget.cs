using System.Globalization;
using Cdax.Core;

namespace Bazaar.Server.Reimport.KanbanTarget;

/// <summary>A task as the re-import target sees it. <see cref="State"/> is the canonical column text of <see cref="KanbanStates"/>.</summary>
/// <param name="State">The stored column: <c>backlog</c>, <c>ready</c>, <c>in_progress</c>, <c>review</c>, <c>done</c> or <c>withdrawn</c>.</param>
/// <param name="OwnerAgentId">The assignee, or null.</param>
/// <param name="Version">The task's optimistic-lock version; the next write must carry it.</param>
public sealed record KanbanTaskView(string State, Guid? OwnerAgentId, long Version);

/// <summary>The outcome of a board write. A refusal carries a stable code; it is data, never an exception.</summary>
public sealed record KanbanBoardResult(bool Ok, long? Version = null, string? Code = null, string? Detail = null)
{
    /// <summary>An applied write that left the task at <paramref name="version"/>.</summary>
    public static KanbanBoardResult Applied(long version) => new(true, version);

    /// <summary>A refused write.</summary>
    public static KanbanBoardResult Refused(string code, string? detail = null) => new(false, null, code, detail);
}

/// <summary>
/// The Kanban board's write path, as the re-import target needs it (doc 76 section 6.4, doc 12). A host module adapts the task service to
/// it (<c>Bazaar.Server.Reimport.KanbanTarget.RyuseiFuda</c>); every method is the task service's own transition or assignment, so the
/// transition table, the gates, the blocked rules and the events apply as they do for anyone else. There is no method that sets a column
/// or an owner directly.
/// </summary>
public interface IKanbanReimportBoard
{
    /// <summary>The task, or null when it does not exist.</summary>
    ValueTask<KanbanTaskView?> GetAsync(Guid taskId, CancellationToken ct);

    /// <summary>Moves the task to <paramref name="state"/> as a normal transition by <paramref name="actor"/>, with <paramref name="via"/> as the reason.</summary>
    ValueTask<KanbanBoardResult> TransitionAsync(Guid taskId, string state, Principal actor, string via, long expectedVersion, CancellationToken ct);

    /// <summary>Sets or clears (<paramref name="ownerAgentId"/> null) the assignee as <paramref name="actor"/>.</summary>
    ValueTask<KanbanBoardResult> AssignAsync(Guid taskId, Guid? ownerAgentId, Principal actor, long expectedVersion, CancellationToken ct);
}

/// <summary>The canonical column texts used for the <c>state</c> field.</summary>
public static class KanbanStates
{
    /// <summary>The five columns (doc 12).</summary>
    public static readonly IReadOnlyList<string> Columns = ["backlog", "ready", "in_progress", "review", "done"];

    /// <summary>The terminal state set only by an import withdrawal. Never written by a re-import.</summary>
    public const string Withdrawn = "withdrawn";
}

/// <summary>
/// The Kanban task re-import target, <see cref="TargetWriteMode.InPlaceVersioned"/> (doc 76 section 6.4). It changes the two fields the board
/// lets anyone change after creation, the column (<c>state</c>) and the assignee (<c>owner</c>), and only through
/// <see cref="IKanbanReimportBoard"/>, so a gate or authority refusal comes back as data and is shown to the human, never forced. The
/// derived Blocked marking is never written, and a withdrawn task is read-only. Title, due date and links have no board writer, so they
/// are not re-importable fields here.
/// </summary>
public sealed class KanbanTaskTarget(IKanbanReimportBoard board) : IReimportTarget
{
    /// <summary>The target kind.</summary>
    public const string TargetKind = "kanban_task";

    /// <summary>The column field.</summary>
    public const string StateField = "state";

    /// <summary>The assignee field. An empty value means unassigned.</summary>
    public const string OwnerField = "owner";

    /// <summary>The offered field is not re-importable.</summary>
    public const string UnsupportedField = "kanban_unsupported_field";

    /// <summary>The task does not exist or cannot be written.</summary>
    public const string NotWritable = "kanban_not_writable";

    /// <summary>Some fields were written before a later one was refused.</summary>
    public const string PartialWrite = "kanban_partial_write";

    /// <inheritdoc />
    public string Kind => TargetKind;

    /// <inheritdoc />
    public TargetWriteMode Mode => TargetWriteMode.InPlaceVersioned;

    /// <inheritdoc />
    public IFieldProjection Projection => KanbanFieldProjection.Instance;

    /// <inheritdoc />
    public IReadOnlySet<ConflictChoice> ConflictChoices { get; } =
        new HashSet<ConflictChoice> { ConflictChoice.TakeTheirs, ConflictChoice.KeepOurs, ConflictChoice.ManualValue };

    /// <inheritdoc />
    public async ValueTask<bool> IsWritableAsync(string targetId, CancellationToken ct) =>
        Guid.TryParse(targetId, out var id)
        && await board.GetAsync(id, ct).ConfigureAwait(false) is { } task
        && task.State != KanbanStates.Withdrawn;

    /// <inheritdoc />
    public async ValueTask<IReadOnlyDictionary<string, string?>> ReadOursAsync(string targetId, CancellationToken ct)
    {
        if (!Guid.TryParse(targetId, out var id) || await board.GetAsync(id, ct).ConfigureAwait(false) is not { } task)
        {
            return new Dictionary<string, string?>();
        }

        return new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            [StateField] = task.State,
            [OwnerField] = task.OwnerAgentId?.ToString("D") ?? string.Empty,
        };
    }

    /// <inheritdoc />
    public async ValueTask<WriteResult> ApplyAsync(
        string targetId, IReadOnlyDictionary<string, string?> fields, Principal actor, ReimportAttribution attribution, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(attribution);
        if (fields.Count == 0 || fields.Any(f => f.Key is not (StateField or OwnerField) || f.Value is null))
        {
            // A re-import never clears a field it did not carry; an empty owner is the explicit "unassigned".
            return WriteResult.Refused(UnsupportedField, "Only state and owner can be re-imported, and neither is cleared by omission.");
        }

        if (!Guid.TryParse(targetId, out var id) || await board.GetAsync(id, ct).ConfigureAwait(false) is not { } task || task.State == KanbanStates.Withdrawn)
        {
            return WriteResult.Refused(NotWritable, "The task does not exist or is withdrawn.");
        }

        var version = task.Version;
        var applied = new List<string>();

        // The gated move first: it is the likeliest to be refused, and a refusal then leaves the task untouched.
        if (fields.TryGetValue(StateField, out var state))
        {
            var moved = await board.TransitionAsync(id, state!, actor, attribution.Via, version, ct).ConfigureAwait(false);
            if (!moved.Ok)
            {
                return WriteResult.Refused(moved.Code ?? "kanban_refused", moved.Detail);
            }

            version = moved.Version ?? version + 1;
            applied.Add(StateField);
        }

        if (fields.TryGetValue(OwnerField, out var owner))
        {
            var assigned = await board.AssignAsync(id, owner!.Length == 0 ? null : Guid.Parse(owner), actor, version, ct).ConfigureAwait(false);
            if (!assigned.Ok)
            {
                return applied.Count == 0
                    ? WriteResult.Refused(assigned.Code ?? "kanban_refused", assigned.Detail)
                    : WriteResult.Refused(PartialWrite, $"Applied {string.Join(',', applied)}; the owner change was refused: {assigned.Code}.");
            }

            version = assigned.Version ?? version + 1;
        }

        return WriteResult.Written(version.ToString(CultureInfo.InvariantCulture));
    }
}

/// <summary>
/// Brings column and assignee text into the canonical form: a column name in any common spelling becomes its <see cref="KanbanStates"/>
/// text, an assignee becomes a lower-case dashed GUID or the empty string. The derived Blocked marking and the withdrawn state are not
/// values a re-import may carry, so they are rejected as data.
/// </summary>
public sealed class KanbanFieldProjection : IFieldProjection
{
    /// <summary>The shared instance.</summary>
    public static KanbanFieldProjection Instance { get; } = new();

    /// <inheritdoc />
    public bool TryProject(string field, string? value, out string? projected, out string? reason)
    {
        projected = null;
        reason = null;
        if (value is null)
        {
            return true;
        }

        switch (field)
        {
            case KanbanTaskTarget.StateField:
                var key = value.Trim().ToLowerInvariant().Replace(' ', '_').Replace('-', '_');
                if (KanbanStates.Columns.Contains(key))
                {
                    projected = key;
                    return true;
                }

                reason = key is "blocked" or KanbanStates.Withdrawn
                    ? "Blocked is derived and withdrawal has its own path; a re-import cannot set either."
                    : "Not one of the five columns.";
                return false;
            case KanbanTaskTarget.OwnerField:
                if (value.Trim().Length == 0)
                {
                    projected = string.Empty;
                    return true;
                }

                if (Guid.TryParse(value.Trim(), out var owner))
                {
                    projected = owner.ToString("D");
                    return true;
                }

                reason = "The owner is not an agent id.";
                return false;
            default:
                reason = "Not a re-importable Kanban field.";
                return false;
        }
    }
}
