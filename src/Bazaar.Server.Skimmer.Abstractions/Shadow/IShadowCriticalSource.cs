namespace Bazaar.Server.Skimmer.Shadow;

/// <summary>
/// Answers "is this message critical for this agent" (doc 13, rules table: blocked, review requested, decision called; an owner
/// message is a separate fact). Optional: when no implementation is registered, or it throws, the message source reports
/// <c>IsCritical = false</c>, which only lowers measured recall while in shadow mode.
/// </summary>
public interface IShadowCriticalSource
{
    /// <summary>True when the message at <paramref name="seq"/> of the GC is critical for the agent.</summary>
    Task<bool> IsCriticalAsync(Guid gcId, long seq, Guid agentId, CancellationToken ct);
}
