namespace Bazaar.Client.RyuseiFuda.Board;

/// <summary>
/// The owner's board write commands (doc 12, Owner board commands [PROPOSED]). The head supplies the implementation; the pane
/// never builds a request itself. Every server outcome is a result; a lost connection or a denied principal is thrown.
/// </summary>
public interface IKanbanBoardCommandClient
{
    /// <summary>Creates a board, or renames <paramref name="projectId"/> when it is given. A null id asks the server to generate one.</summary>
    Task<CreateBoardResult> CreateBoardAsync(string name, Guid? projectId, CancellationToken ct);

    /// <summary>Pins a GC message as a Backlog card on <paramref name="projectId"/>.</summary>
    Task<PinCardResult> PinCardAsync(Guid projectId, Guid gcId, Guid messageId, string title, CancellationToken ct);

    /// <summary>Adds the edge "<paramref name="blockerId"/> blocks <paramref name="blockedId"/>".</summary>
    Task<EdgeResult> AddEdgeAsync(Guid projectId, Guid blockerId, Guid blockedId, CancellationToken ct);

    /// <summary>Removes the edge "<paramref name="blockerId"/> blocks <paramref name="blockedId"/>".</summary>
    Task<EdgeResult> RemoveEdgeAsync(Guid projectId, Guid blockerId, Guid blockedId, CancellationToken ct);
}

/// <summary>Outcome of <c>board.create</c>.</summary>
public abstract record CreateBoardResult
{
    /// <summary>The board exists with that name. <paramref name="ProjectId"/> is its id.</summary>
    public sealed record Applied(Guid ProjectId) : CreateBoardResult;

    /// <summary>The name was blank or too long, or the answer was not understood. Nothing changed.</summary>
    public sealed record Invalid(string Reason) : CreateBoardResult;
}

/// <summary>Outcome of <c>board.card.create</c>.</summary>
public abstract record PinCardResult
{
    /// <summary>The card was created. <paramref name="TaskId"/> is its id.</summary>
    public sealed record Created(Guid TaskId) : PinCardResult;

    /// <summary>The message does not exist or is in another GC. Nothing changed.</summary>
    public sealed record Refused(string Reason) : PinCardResult;

    /// <summary>The request was not valid (empty id, blank title), or the answer was not understood. Nothing changed.</summary>
    public sealed record Invalid(string Reason) : PinCardResult;
}

/// <summary>Outcome of <c>board.edge</c>. One case per server status.</summary>
public abstract record EdgeResult
{
    /// <summary>The edge was added.</summary>
    public sealed record Added : EdgeResult;

    /// <summary>The edge was removed.</summary>
    public sealed record Removed : EdgeResult;

    /// <summary>There was no such edge to remove.</summary>
    public sealed record NotPresent : EdgeResult;

    /// <summary>One of the cards does not exist.</summary>
    public sealed record NotFound : EdgeResult;

    /// <summary>The cards are on different boards.</summary>
    public sealed record CrossProject : EdgeResult;

    /// <summary>A card cannot block itself.</summary>
    public sealed record SelfEdge : EdgeResult;

    /// <summary>The edge already exists.</summary>
    public sealed record Duplicate : EdgeResult;

    /// <summary>The edge would close a cycle. <paramref name="Path"/> lists the card ids on it.</summary>
    public sealed record Cycle(IReadOnlyList<Guid> Path) : EdgeResult;

    /// <summary>The blocked card already has the most blockers the server allows.</summary>
    public sealed record TooManyBlockers : EdgeResult;

    /// <summary>The request was not valid, or the answer was not understood. Nothing changed.</summary>
    public sealed record Invalid(string Reason) : EdgeResult;
}
