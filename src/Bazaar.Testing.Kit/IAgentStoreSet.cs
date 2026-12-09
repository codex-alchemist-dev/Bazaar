using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Data;

namespace Bazaar.Testing.Kit;

/// <summary>
/// The four durable stores a turn run touches, over one backing store (in memory or Postgres). A conformance class gets one per
/// test and runs the same contract against it.
/// </summary>
public interface IAgentStoreSet
{
    /// <summary>The turn rows.</summary>
    ITurnStore Turns { get; }

    /// <summary>The turn-step rows (the transcript).</summary>
    ITurnStepStore Steps { get; }

    /// <summary>The per-agent lease.</summary>
    ILeaseStore Leases { get; }

    /// <summary>The agent inbox.</summary>
    IInboxStore Inbox { get; }

    /// <summary>Creates an agent row the turn rows can refer to, and returns its id.</summary>
    Task<Guid> NewAgentAsync(CancellationToken cancellationToken);
}
