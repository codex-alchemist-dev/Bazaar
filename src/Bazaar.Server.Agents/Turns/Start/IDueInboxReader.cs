using Bazaar.Server.Agents.Data;

namespace Bazaar.Server.Agents.Turns.Start;

/// <summary>
/// Reads the due pending inbox items of one agent without claiming them. A seam over <see cref="IInboxStore.PeekDueAsync"/>
/// so <see cref="TurnStarter"/> can be tested without PostgreSQL.
/// </summary>
public interface IDueInboxReader
{
    Task<IReadOnlyList<InboxRow>> PeekDueAsync(Guid agentId, int limit, CancellationToken ct);
}

/// <summary>The production <see cref="IDueInboxReader"/>: a thin wrapper over <see cref="IInboxStore"/>.</summary>
public sealed class InboxDueReader(IInboxStore inbox) : IDueInboxReader
{
    public Task<IReadOnlyList<InboxRow>> PeekDueAsync(Guid agentId, int limit, CancellationToken ct) =>
        inbox.PeekDueAsync(agentId, limit, ct);
}
