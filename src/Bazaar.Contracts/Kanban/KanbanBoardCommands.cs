using Bazaar.Contracts.Wire;

namespace Bazaar.Contracts.Kanban;

/// <summary>Payload of the <c>board.create</c> request: create or rename one board (doc 12, Owner board commands [PROPOSED]).</summary>
/// <param name="ProjectId">Board to create or rename. <see cref="Guid.Empty"/> asks the server to generate one.</param>
/// <param name="Name">Display name. Trimmed by the server; must not be blank and is at most 120 characters.</param>
[WirePayload(WireTypes.BoardCreate)]
public sealed record KanbanBoardCreateRequest(Guid ProjectId, string Name);

/// <summary>The wire spelling of <see cref="KanbanBoardCreateReply.Status"/>.</summary>
public static class KanbanBoardCreateStatuses
{
    /// <summary>The board row exists with that name; <see cref="KanbanBoardCreateReply.ProjectId"/> is its id.</summary>
    public const string Applied = "applied";

    /// <summary>The name was blank or too long. Nothing changed.</summary>
    public const string Invalid = "invalid";
}

/// <summary>Reply to <c>board.create</c>. Every outcome is a reply; only a malformed payload or a denied principal is a wire error.</summary>
/// <param name="Status">One of <see cref="KanbanBoardCreateStatuses"/>.</param>
/// <param name="ProjectId">The board's id (the generated one when the request carried an empty id). Null when invalid.</param>
/// <param name="Reason">Why the request was invalid, in words the owner can read. Null when applied.</param>
[WirePayload]
public sealed record KanbanBoardCreateReply(string Status, Guid? ProjectId, string? Reason = null);

/// <summary>Payload of the <c>board.card.create</c> request: pin a GC message as a Backlog card (doc 12, Pinning).</summary>
/// <param name="ProjectId">Board the card is created on.</param>
/// <param name="GcId">GC the pin is made from. The message must be in this GC.</param>
/// <param name="MessageId">The message that becomes the card's origin.</param>
/// <param name="Title">Card title. Must not be blank.</param>
[WirePayload(WireTypes.BoardCardCreate)]
public sealed record KanbanCardCreateRequest(Guid ProjectId, Guid GcId, Guid MessageId, string Title);

/// <summary>The wire spelling of <see cref="KanbanCardCreateReply.Status"/>.</summary>
public static class KanbanCardCreateStatuses
{
    /// <summary>The card was created; <see cref="KanbanCardCreateReply.TaskId"/> is its id.</summary>
    public const string Created = "created";

    /// <summary>The message does not exist, or is in another GC. Nothing changed.</summary>
    public const string Refused = "refused";

    /// <summary>The request was not valid (empty id, blank title). Nothing changed.</summary>
    public const string Invalid = "invalid";
}

/// <summary>Reply to <c>board.card.create</c>. Every outcome is a reply; only a malformed payload or a denied principal is a wire error.</summary>
/// <param name="Status">One of <see cref="KanbanCardCreateStatuses"/>.</param>
/// <param name="TaskId">The new card's id when created, otherwise null.</param>
/// <param name="Reason">Why the request was refused or invalid, in words the owner can read. Null when created.</param>
[WirePayload]
public sealed record KanbanCardCreateReply(string Status, Guid? TaskId, string? Reason = null);

/// <summary>Payload of the <c>board.edge</c> request: add or remove one "blocker blocks blocked" edge (doc 12, Dependencies).</summary>
/// <param name="ProjectId">Board both cards belong to.</param>
/// <param name="BlockerId">The card that must finish first.</param>
/// <param name="BlockedId">The card that waits.</param>
/// <param name="Remove">True removes the edge; false adds it.</param>
[WirePayload(WireTypes.BoardEdge)]
public sealed record KanbanEdgeRequest(Guid ProjectId, Guid BlockerId, Guid BlockedId, bool Remove);

/// <summary>The wire spelling of <see cref="KanbanEdgeReply.Status"/>. All but <c>invalid</c> are the task service's edge statuses.</summary>
public static class KanbanEdgeStatuses
{
    /// <summary>The edge was added.</summary>
    public const string Added = "added";

    /// <summary>The edge was removed.</summary>
    public const string Removed = "removed";

    /// <summary>There was no such edge to remove.</summary>
    public const string NotPresent = "not_present";

    /// <summary>One of the cards does not exist.</summary>
    public const string NotFound = "not_found";

    /// <summary>The cards are on different boards.</summary>
    public const string CrossProject = "cross_project";

    /// <summary>A card cannot block itself.</summary>
    public const string SelfEdge = "self_edge";

    /// <summary>The edge already exists.</summary>
    public const string Duplicate = "duplicate";

    /// <summary>The edge would close a cycle; <see cref="KanbanEdgeReply.CyclePath"/> lists it.</summary>
    public const string Cycle = "cycle";

    /// <summary>The blocked card already has the most blockers the server allows.</summary>
    public const string TooManyBlockers = "too_many_blockers";

    /// <summary>The project holds more tasks than <c>kanban.max_tasks_per_project</c> allows, so its graph is too large for the cycle check. Nothing changed.</summary>
    public const string GraphTooLarge = "graph_too_large";

    /// <summary>The request was not valid (empty id, or the cards are not in <c>ProjectId</c>). Nothing changed.</summary>
    public const string Invalid = "invalid";
}

/// <summary>Reply to <c>board.edge</c>. Every outcome is a reply; only a malformed payload or a denied principal is a wire error.</summary>
/// <param name="Status">One of <see cref="KanbanEdgeStatuses"/>.</param>
/// <param name="CyclePath">The card ids on the cycle when the status is <c>cycle</c>, otherwise empty.</param>
/// <param name="Reason">Why the request was invalid, in words the owner can read. Null otherwise.</param>
[WirePayload]
public sealed record KanbanEdgeReply(string Status, IReadOnlyList<Guid> CyclePath, string? Reason = null);
