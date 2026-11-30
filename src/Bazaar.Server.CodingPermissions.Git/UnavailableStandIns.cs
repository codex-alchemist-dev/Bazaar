using Bazaar.Degradation;
using Bazaar.Server.CodingGit;
using Bazaar.Server.CodingPermissions;
using Bazaar.Server.Identity;
using Bazaar.Server.Security.Taint;
using ServerSessionTaint = Bazaar.Server.Security.Taint.SessionTaint;

namespace Bazaar.Server.CodingPermissions.Git;

/// <summary>
/// The agent freeze when the kill switch is not installed. It fails closed: every agent reads as frozen, so nothing is pushed, and a
/// freeze request fails with <see cref="PartUnavailableException"/> instead of silently doing nothing.
/// </summary>
/// <param name="part">What is missing.</param>
internal sealed class UnavailableAgentFreeze(DegradedPart part) : IAgentFreeze
{
    /// <inheritdoc />
    public ValueTask<bool> IsFrozenAsync(string agentId, CancellationToken cancellationToken) => ValueTask.FromResult(true);

    /// <inheritdoc />
    public ValueTask FreezeAsync(string agentId, string reason, CancellationToken cancellationToken) => throw new PartUnavailableException(part);
}

/// <summary>
/// The agent state reader when the quarantine store, the running turns or the taint store are not installed. It fails closed the
/// same way the real reader does on a failed read: every agent is quarantined and hard-tainted.
/// </summary>
internal sealed class UnavailableAgentStateReader : IAgentStateReader
{
    internal static UnavailableAgentStateReader Instance { get; } = new();

    /// <inheritdoc />
    public bool IsQuarantined(string agentId) => true;

    /// <inheritdoc />
    public ServerSessionTaint TaintFor(string agentId) => new(TaintState.Hard, []);
}

/// <summary>The push session records when the running turns or the taint store are not installed: no session is found, which denies the push.</summary>
internal sealed class NoPushSessionRecords : IPushSessionRecords
{
    internal static NoPushSessionRecords Instance { get; } = new();

    /// <inheritdoc />
    public ValueTask<PushSessionRecord?> FindAsync(PushGateRequest request, CancellationToken cancellationToken) =>
        ValueTask.FromResult<PushSessionRecord?>(null);
}

/// <summary>The generic tool policy when the security module's policy engine is not installed. Every call is denied, never allowed.</summary>
/// <param name="part">What is missing.</param>
internal sealed class DenyAllGenericToolPolicy(DegradedPart part) : IGenericToolPolicy
{
    /// <inheritdoc />
    public GenericPolicyDecision Evaluate(ToolCallContext context) =>
        new(PermissionOutcome.Deny, "The tool policy engine is not installed (" + part.Reason + ").");
}
