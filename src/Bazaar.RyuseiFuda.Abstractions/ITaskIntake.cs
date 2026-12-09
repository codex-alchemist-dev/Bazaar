namespace Bazaar.RyuseiFuda.Kanban;

/// <summary>Why <see cref="ITaskIntake.CreateAsync"/> did or did not create a card.</summary>
public enum IntakeCreateStatus
{
    /// <summary>A Backlog card was created.</summary>
    Created,

    /// <summary>A card that is not Done or withdrawn already has this title (and objective). Nothing was written; <see cref="IntakeCreateResult.TaskId"/> names it.</summary>
    Duplicate,

    /// <summary>The objective already has the maximum of open agent-created cards.</summary>
    ObjectiveCap,

    /// <summary>The board already has the maximum of open agent-created cards, or of tasks.</summary>
    ProjectCap,

    /// <summary>The origin GC does not exist.</summary>
    UnknownGc,
}

/// <summary>A request to create a card without a GC message (docs/design/12, "Agent task creation (intake)" [PROPOSED]).</summary>
/// <param name="ProjectId">The board.</param>
/// <param name="OriginGcId">The GC of the calling turn; the card's origin GC and where its reason line is posted.</param>
/// <param name="Title">The card title, already trimmed and length-checked by the caller.</param>
/// <param name="ObjectivePath">The Vault path of the roadmap objective the card advances (stored as a <c>vault_doc</c> link), or null.</param>
/// <param name="MaxOpenPerObjective">The most open agent-created cards one objective may hold.</param>
/// <param name="MaxOpenPerProject">The most open agent-created cards one board may hold.</param>
public sealed record IntakeCreateRequest(
    Guid ProjectId, Guid OriginGcId, string Title, string? ObjectivePath, int MaxOpenPerObjective, int MaxOpenPerProject);

/// <summary>The outcome of <see cref="ITaskIntake.CreateAsync"/>. <see cref="TaskId"/> is set for <see cref="IntakeCreateStatus.Created"/> and <see cref="IntakeCreateStatus.Duplicate"/>.</summary>
public sealed record IntakeCreateResult(IntakeCreateStatus Status, Guid? TaskId, long Version);

/// <summary>
/// The narrow way for agent task creation into the task service (docs/design/12, "Agent task creation (intake)" [PROPOSED]). It creates a
/// Backlog card, never a later column, under the caps in the request, in one transaction with its <c>task.created</c> event and links.
/// </summary>
public interface ITaskIntake
{
    /// <summary>Creates the card as <paramref name="actor"/> (an agent). The limits are checked under a per-board lock, so two calls cannot both pass a cap.</summary>
    Task<IntakeCreateResult> CreateAsync(IntakeCreateRequest request, TaskActor actor, CancellationToken ct = default);
}
