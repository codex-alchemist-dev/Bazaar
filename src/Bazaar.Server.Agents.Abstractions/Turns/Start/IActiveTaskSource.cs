namespace Bazaar.Server.Agents.Turns.Start;

/// <summary>
/// Names the card an agent is working on right now, so a turn woken for another reason (a mention, a digest, a shift wrap-up, a trigger) still
/// has the card's task session, and with it the worktree the coding tools run in. Without it a card owner's second wake finds
/// <c>no_worktree</c> on every coding tool (found in the real-model loop evaluation, reports/loop-real-model-2026-12-13.md). A component that owns
/// cards registers one; the agent runtime references none.
/// </summary>
public interface IActiveTaskSource
{
    /// <summary>The card the agent holds In progress (the one worked longest when it holds several), or null when it holds none.</summary>
    Task<ActiveTask?> ActiveTaskAsync(Guid agentId, CancellationToken cancellationToken);
}

/// <summary>The card an agent is working on and the GC it is discussed in.</summary>
public sealed record ActiveTask(Guid TaskId, Guid? GcId);
