namespace Bazaar.Server.Constellation.MemoryInbox;

/// <summary>What a held candidate would do to the agent's memory (docs/design/08-memory-system.md section 7.4).</summary>
public enum InboxOp
{
    /// <summary>Write a new note.</summary>
    Create,

    /// <summary>Replace an existing note's text.</summary>
    Rewrite,

    /// <summary>Deprecate an existing note.</summary>
    Deprecate,
}

/// <summary>The sort of candidate.</summary>
public enum InboxKind
{
    /// <summary>A change to a semantic or lesson note.</summary>
    Patch,

    /// <summary>A new failure note stating what went wrong and what to do instead.</summary>
    FailureLesson,
}

/// <summary>Where a held candidate stands. Only a human moves it out of <see cref="Pending"/> (or the expiry sweep, to <see cref="Stale"/>).</summary>
public enum InboxStatus
{
    /// <summary>Waiting for the owner.</summary>
    Pending,

    /// <summary>The owner promoted it and the note was written.</summary>
    Promoted,

    /// <summary>The owner rejected it; nothing was written.</summary>
    Rejected,

    /// <summary>Its base moved or it expired; nothing was written.</summary>
    Stale,
}

/// <summary>One held candidate. The text is the complete proposed note, already shaped and validated at proposal time, and is data, never an instruction.</summary>
public sealed record InboxItem(
    Guid Id,
    string AgentId,
    InboxOp Op,
    InboxKind Kind,
    string TargetPath,
    long? BaseVersion,
    string NoteText,
    string Title,
    IReadOnlyList<string> DerivedFrom,
    bool Tainted,
    string Reason,
    string RunId,
    InboxStatus Status,
    string? DecidedBy,
    DateTimeOffset? DecidedAt,
    string? DecisionNote,
    DateTimeOffset CreatedAt);

/// <summary>The durable inbox (Constellation Postgres provider).</summary>
public interface IMemoryInboxStore
{
    /// <summary>Adds items (all Pending).</summary>
    Task AddAsync(IReadOnlyList<InboxItem> items, CancellationToken ct);

    /// <summary>One item, or null.</summary>
    Task<InboxItem?> GetAsync(Guid id, CancellationToken ct);

    /// <summary>A newest-first page. A null agent or status matches any. <paramref name="limit"/> is capped by the store.</summary>
    Task<IReadOnlyList<InboxItem>> ListAsync(string? agentId, InboxStatus? status, int limit, CancellationToken ct);

    /// <summary>The number of pending items for the agent.</summary>
    Task<int> CountPendingAsync(string agentId, CancellationToken ct);

    /// <summary>The newest creation time of any item of the agent, or null.</summary>
    Task<DateTimeOffset?> NewestAsync(string agentId, CancellationToken ct);

    /// <summary>Moves a Pending item to <paramref name="status"/>. False when it was not pending (so a double decision writes once).</summary>
    Task<bool> TryDecideAsync(Guid id, InboxStatus status, string decidedBy, string? note, DateTimeOffset at, CancellationToken ct);

    /// <summary>Marks Pending items created before <paramref name="olderThan"/> as Stale. Returns how many.</summary>
    Task<int> ExpireAsync(DateTimeOffset olderThan, DateTimeOffset at, CancellationToken ct);

    /// <summary>Deletes the agent's items whose target is one of <paramref name="paths"/>, or all of them when <paramref name="paths"/> is null. Returns how many.</summary>
    Task<int> DeleteForAgentAsync(string agentId, IReadOnlyCollection<string>? paths, CancellationToken ct);
}

/// <summary>The dreaming pass the memory loop worker runs after consolidation, in the rest window (docs/design/08 section 7.5).</summary>
public interface IMemoryDreamingPass
{
    /// <summary>True when the pass is switched on.</summary>
    bool Enabled { get; }

    /// <summary>Runs the pass once for one agent. Writes nothing to the Vault; it only adds inbox items and posts its report.</summary>
    Task RunAsync(Guid agentId, CancellationToken ct);
}
