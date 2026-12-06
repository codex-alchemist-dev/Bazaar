using Bazaar.Contracts.Soul;
using Bazaar.Server.Agents.Data;
using Bazaar.Souls.Abstractions;

namespace Bazaar.Server.Souls.Retirement;

/// <summary>
/// Runs Soul retirement when an agent enters Retired (doc 06 lifecycle; doc 07 "Retirement": revoke Passport entries and tokens).
/// It resolves the agent's Soul before the coordinator ends the binding, then runs the coordinator. An agent with no Soul binding
/// has nothing to retire here. The request covers both of the agent's VMs and holds their disks per the retention setting (doc 07,
/// <c>soul.retirement.vm_retention</c>: until the owner confirms by default). <see cref="ConfirmVmDeletionAsync"/> is the owner's
/// confirmation entry point.
/// </summary>
public sealed class SoulRetirementObserver(ISoulBindings bindings, RetirementCoordinator coordinator, RetirementRequestFactory? requests = null, VmRetentionFollowUp? followUp = null, TimeProvider? clock = null) : IAgentLifecycleObserver
{
    /// <summary>
    /// Runs the retirement again with the owner's confirmation, which lifts the retention hold so the child disks are deleted (and then
    /// the parents, when they qualify). Finished steps are not repeated. The Soul id is the one the agent was retired under.
    /// </summary>
    public async Task<RetirementReport> ConfirmVmDeletionAsync(SoulRetirementSubject subject, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subject);
        var request = requests is null
            ? new RetirementRequest(subject, OwnerConfirmedVmDeletion: true)
            : await requests.BuildAsync(subject, ownerConfirmed: true, cancellationToken).ConfigureAwait(false);
        return await coordinator.RetireAsync(request, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Runs the retirement again without the owner's confirmation, with a day window counted from <paramref name="retiredAt"/>: disks
    /// whose window has passed are deleted, the rest stay. A scheduled sweep calls this for retired agents (<see cref="VmRetentionSweepJobHandler"/>).
    /// </summary>
    public async Task<RetirementReport> ReleaseDueVmDisksAsync(SoulRetirementSubject subject, DateTimeOffset retiredAt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subject);
        var request = requests is null
            ? new RetirementRequest(subject)
            : await requests.BuildAsync(subject, ownerConfirmed: false, cancellationToken, retiredAt).ConfigureAwait(false);
        return await coordinator.RetireAsync(request, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task AgentRetiredAsync(Guid agentId, CancellationToken cancellationToken)
    {
        var soul = await bindings.ResolveAsync(agentId, cancellationToken).ConfigureAwait(false);
        if (soul is not { } bound)
            return;
        var subject = new SoulRetirementSubject(bound.SoulId, agentId);
        var request = requests is null
            ? new RetirementRequest(subject)
            : await requests.BuildAsync(subject, ownerConfirmed: false, cancellationToken).ConfigureAwait(false);
        var report = await coordinator.RetireAsync(request, cancellationToken).ConfigureAwait(false);
        // Held VM disks get a follow-up: the owner card and the sweep that releases day-window disks.
        if (followUp is not null)
            await followUp.ScheduleAsync(report, (clock ?? TimeProvider.System).GetUtcNow(), cancellationToken).ConfigureAwait(false);
    }
}
