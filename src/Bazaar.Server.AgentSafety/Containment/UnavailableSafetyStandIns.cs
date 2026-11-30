using Bazaar.Degradation;
using Bazaar.Server.Agents.Scheduling;
using Bazaar.Server.AgentSafety.AutoContainment;
using Bazaar.Server.Security.KillSwitch;
using Bazaar.Server.Security.Quarantine;
using Bazaar.Server.VmMounts.Abstractions;

namespace Bazaar.Server.AgentSafety.Containment;

// Fail-closed stand-ins for the parts of agent safety whose services come from another module (BAZAAR-COMPONENTS.md 4.3). Each one
// refuses or reports "contained", never allows. A stop that is already in force stays in force.

/// <summary>
/// <see cref="IAgentContainment"/> for a host with no audit log or no owner key registry. Contain still records the agent as
/// contained and revokes its tokens and pauses its VMs (best effort), then throws, because the network and mount legs and the audit
/// record cannot run, so the stop stays in force and the gap is visible. A release challenge is never issued and a release is always
/// denied: nobody can lift containment without the owner key registry and the audit log.
/// </summary>
public sealed class UnavailableAgentContainment(
    DegradedPart part,
    IContainmentStateStore store,
    IAgentTokenRevoker revoker,
    IVmPauser pauser,
    TimeProvider? timeProvider = null) : IAgentContainment
{
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

    /// <inheritdoc />
    public async Task ContainAsync(string agentId, string actorId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(agentId);
        ArgumentException.ThrowIfNullOrWhiteSpace(actorId);
        agentId = AgentIds.Canonical(agentId);
        var failures = new List<Exception> { new PartUnavailableException(part) };

        await StepAsync(failures, () => store.AddAsync(new ContainedAgent(agentId, _time.GetUtcNow(), actorId), ct)).ConfigureAwait(false);
        await StepAsync(failures, () => revoker.RevokeAsync(agentId, ct)).ConfigureAwait(false);
        await StepAsync(failures, () => pauser.PauseAsync(agentId, ct)).ConfigureAwait(false);

        if (failures.Count == 1)
        {
            throw failures[0];
        }

        throw new AggregateException("The agent could not be fully contained.", failures);
    }

    /// <inheritdoc />
    public Task<ReleaseChallenge?> IssueReleaseChallengeAsync(string agentId, string deviceId, CancellationToken ct = default) =>
        Task.FromResult<ReleaseChallenge?>(null);

    /// <inheritdoc />
    public Task<ContainmentReleaseResult> ReleaseAsync(string agentId, ContainmentReleaseRequest request, CancellationToken ct = default) =>
        Task.FromResult(new ContainmentReleaseResult(ContainmentReleaseOutcome.Denied));

    private static async Task StepAsync(List<Exception> failures, Func<Task> step)
    {
        try
        {
            await step().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            failures.Add(ex);
        }
    }
}

/// <summary>
/// <see cref="IKillSwitchAuditSink"/> for a host with no audit log. An engage is accepted without a record, so containment still
/// runs (more stop is the safe side). A resume throws: the engine restores the stop when its record cannot be written, so a stop is
/// never lifted without a record.
/// </summary>
public sealed class UnavailableKillSwitchAuditSink(DegradedPart part) : IKillSwitchAuditSink
{
    /// <inheritdoc />
    public Task RecordAsync(KillSwitchAuditEntry entry, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return entry.Action == KillSwitchAction.Engaged ? Task.CompletedTask : Task.FromException(new PartUnavailableException(part));
    }
}

/// <summary><see cref="IAgentWakeGate"/> for a host with no kill switch engine: every wake is denied.</summary>
public sealed class UnavailableWakeGate(DegradedPart part) : IAgentWakeGate
{
    /// <inheritdoc />
    public WakeGateDecision Check(Guid agentId) => WakeGateDecision.Deny("The kill switch is " + part.Reason + ", so no wake is allowed.");
}

/// <summary><see cref="ICanarySink"/> for a host with no kill switch engine. A canary report is never dropped, so it throws.</summary>
public sealed class UnavailableCanarySink(DegradedPart part) : ICanarySink
{
    /// <inheritdoc />
    public ValueTask ReportCanaryUseAsync(CanaryUseReport report, CancellationToken ct) =>
        ValueTask.FromException(new PartUnavailableException(part));
}

/// <summary><see cref="IAgentStop"/> for a host with no kill switch engine. Engage throws and resume is denied.</summary>
public sealed class UnavailableAgentStop(DegradedPart part) : IAgentStop
{
    /// <inheritdoc />
    public Task EngageAsync(string agentId, string actorId, string reason, CancellationToken ct = default) =>
        Task.FromException(new PartUnavailableException(part));

    /// <inheritdoc />
    public Task<ContainmentReleaseResult> ResumeAsync(string agentId, string reason, ContainmentReleaseRequest request, CancellationToken ct = default) =>
        Task.FromResult(new ContainmentReleaseResult(ContainmentReleaseOutcome.Denied));
}

/// <summary><see cref="IAutoContainmentUndo"/> for a host with no audit log. Nothing is undone.</summary>
public sealed class UnavailableAutoContainmentUndo : IAutoContainmentUndo
{
    /// <inheritdoc />
    public Task<AutoContainmentUndoResult> UndoAsync(string agentId, ContainmentReleaseRequest request, CancellationToken ct = default) =>
        Task.FromResult(new AutoContainmentUndoResult(AutoContainmentUndoOutcome.ReleaseRefused, new ContainmentReleaseResult(ContainmentReleaseOutcome.Denied)));
}
