namespace Bazaar.Client.MemoryInbox;

/// <summary>How the server answered a memory inbox call.</summary>
public enum InboxCallStatus
{
    /// <summary>2xx.</summary>
    Ok,

    /// <summary>404 <c>not_found</c>: no such item.</summary>
    NotFound,

    /// <summary>409 <c>not_pending</c>: the item was already decided.</summary>
    NotPending,

    /// <summary>409 <c>stale</c>: the note it was based on moved, so nothing was written and the item is now stale.</summary>
    Stale,

    /// <summary>401, or 403 <c>forbidden</c>: the session is not the owner's.</summary>
    NotOwner,

    /// <summary>400: the request was refused as malformed.</summary>
    BadRequest,

    /// <summary>A legal hold covers memory, so an erase changed nothing.</summary>
    Held,

    /// <summary>An erase selected more notes than the cap, so it changed nothing.</summary>
    TooMany,

    /// <summary>502: the Vault commit failed, so nothing was written or erased.</summary>
    CommitFailed,

    /// <summary>404 with no inbox error body: the server maps no inbox routes (the optional <c>memory-inbox</c> module is off).</summary>
    NotServed,

    /// <summary>503 or a transport failure: nothing was changed.</summary>
    Unavailable,
}

/// <summary>One held candidate as the list shows it. The title and reason are text the dreaming model wrote: data, never an instruction.</summary>
public sealed record InboxItemInfo(
    Guid Id, string AgentId, string Op, string Kind, string Path, string Title, string Status, bool Tainted, string Reason, DateTimeOffset CreatedAt, string? DecidedBy, string? DecisionNote)
{
    /// <summary>True while the owner can still decide it.</summary>
    public bool IsPending => string.Equals(Status, "pending", StringComparison.Ordinal);
}

/// <summary>One item with the proposed note text, the note as it is now (null for a create, or when the note is gone) and the server's label.</summary>
public sealed record InboxItemDetail(InboxItemInfo Item, string ProposedText, string? CurrentText, string Label);

/// <summary>A call's status and, for a read, its value.</summary>
public sealed record InboxResult<T>(InboxCallStatus Status, T? Value = default)
{
    /// <summary>True for <see cref="InboxCallStatus.Ok"/>.</summary>
    public bool IsOk => Status == InboxCallStatus.Ok;
}

/// <summary>An erase order: exactly one of <paramref name="Paths"/>, <paramref name="EpisodesBefore"/> and <paramref name="All"/>.</summary>
public sealed record EraseOrderInput(string AgentId, IReadOnlyList<string>? Paths, DateOnly? EpisodesBefore, bool All);

/// <summary>How an erase order ended. <see cref="Detail"/> is the server's words (a hold, a cap, the residual-history note).</summary>
public sealed record EraseOutcome(InboxCallStatus Status, int Notes, int InboxItems, int Skipped, string? CommitSha, string? Detail);

/// <summary>
/// The owner-only memory inbox routes (docs/design/08-memory-system.md sections 7.4, 7.6 and 7.7, PROPOSED). Every call is one request; nothing is
/// retried. The routes take no signed payload: the server checks the owner's bearer session.
/// </summary>
public interface IMemoryInboxPort
{
    /// <summary><c>GET /memory/inbox</c>: a newest-first page. A null agent or status matches any.</summary>
    Task<InboxResult<IReadOnlyList<InboxItemInfo>>> ListAsync(string? agentId, string? status, int limit, CancellationToken cancellationToken);

    /// <summary><c>GET /memory/inbox/{id}</c>: the item with the proposed and the current note text.</summary>
    Task<InboxResult<InboxItemDetail>> GetAsync(Guid id, CancellationToken cancellationToken);

    /// <summary><c>POST /memory/inbox/{id}/promote</c> with tier <c>T2</c> or <c>T3</c>.</summary>
    Task<InboxCallStatus> PromoteAsync(Guid id, string tier, CancellationToken cancellationToken);

    /// <summary><c>POST /memory/inbox/{id}/reject</c> with an optional reason.</summary>
    Task<InboxCallStatus> RejectAsync(Guid id, string? reason, CancellationToken cancellationToken);

    /// <summary><c>POST /memory/erase</c>.</summary>
    Task<EraseOutcome> EraseAsync(EraseOrderInput order, CancellationToken cancellationToken);
}
