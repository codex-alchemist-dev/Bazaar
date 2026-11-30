namespace Bazaar.Server.Skimmer.Promotion;

/// <summary>Why the Skimmer wakes an agent (doc 13, "Placement" table, "Failure" and "Settings").</summary>
public enum PromotionReason
{
    /// <summary>The message mentions the agent (rules stage).</summary>
    Mention,

    /// <summary>The message is in a DM with the agent (rules stage).</summary>
    Dm,

    /// <summary>A critical message: blocked, review requested, decision called or an owner message (rules stage).</summary>
    Critical,

    /// <summary>The scored path promoted a digest item early (wake reason <c>Skimmer-promoted</c>, doc 06).</summary>
    Scored,

    /// <summary>The scorer is in a full outage and <c>skimmer.outage_policy</c> is <c>wake_all</c>.</summary>
    Outage,

    /// <summary>An item sat pending for <c>skimmer.forced_wake_after_minutes</c>.</summary>
    Forced,
}

/// <summary>One wake the Skimmer asks for. Ids only, never message text.</summary>
/// <param name="AgentId">The agent to wake.</param>
/// <param name="GcId">The GC of the message behind the wake.</param>
/// <param name="Seq">The message's sequence number in that GC.</param>
/// <param name="Reason">Why the wake is asked for.</param>
public sealed record PromotionWake(Guid AgentId, Guid GcId, long Seq, PromotionReason Reason);

/// <summary>
/// Where a Skimmer wake lands: a due-now <c>inbox_item</c> (doc 13, "Placement" step 5). The Skimmer module has no inbox writer of its own; the GC side supplies one.
/// </summary>
public interface IPromotionSink
{
    /// <summary>False for the stand-in used when no inbox is registered. Nothing wakes through an unavailable sink.</summary>
    bool IsAvailable { get; }

    /// <summary>
    /// Writes the wake. Returns false when the same wake already exists (a duplicate is a no-op, doc 13 "Idempotency"). Throws when the
    /// inbox cannot take it, so the caller does not record the message as decided.
    /// </summary>
    Task<bool> WakeAsync(PromotionWake wake, CancellationToken ct);
}

/// <summary>Counts the wakes the Skimmer made live, for the scored-wake cap (doc 13, "Scored cap").</summary>
public interface IScoredWakeLedger
{
    /// <summary>
    /// How many live (non-shadow) wake decisions the agent has had since <paramref name="since"/>. With <paramref name="scoredOnly"/> only
    /// the scored path counts; otherwise the mention, DM, critical and scored paths do.
    /// </summary>
    Task<int> CountLiveWakesAsync(Guid agentId, DateTimeOffset since, bool scoredOnly, CancellationToken ct);
}

/// <summary>Whether an agent is inside its curfew (doc 09 owns availability; doc 13, "Design": a forced wake in curfew needs a setting).</summary>
public interface IAgentCurfewProbe
{
    /// <summary>True in curfew, false outside it, null when unknown (no schedule, or the schedule cannot be read).</summary>
    Task<bool?> IsInCurfewAsync(Guid agentId, DateTimeOffset now, CancellationToken ct);
}

/// <summary>A digest item still pending past the forced-wake age.</summary>
/// <param name="AgentId">The agent the digest item is for.</param>
/// <param name="GcId">The GC of the message behind the item.</param>
/// <param name="Seq">The message's sequence number.</param>
public sealed record OverdueDigestItem(Guid AgentId, Guid GcId, long Seq);

/// <summary>Finds digest items that have been pending since before a cutoff and have not been force-woken yet (doc 13, "Failure"). The GC side implements it.</summary>
public interface IOverdueDigestSource
{
    /// <summary>
    /// Up to <paramref name="limit"/> pending digest items enqueued at or before <paramref name="createdBefore"/>, oldest first, with no forced
    /// wake yet, for agents not in <paramref name="excludedAgents"/> (the caller skips an agent it cannot wake now, so one blocked agent
    /// cannot starve the rest).
    /// </summary>
    Task<IReadOnlyList<OverdueDigestItem>> ListOverdueAsync(
        DateTimeOffset createdBefore, int limit, IReadOnlyCollection<Guid> excludedAgents, CancellationToken ct);
}
