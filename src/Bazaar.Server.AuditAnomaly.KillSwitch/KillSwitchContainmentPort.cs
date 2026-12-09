using Bazaar.Server.AgentSafety.AutoContainment;
using Bazaar.Server.Security.KillSwitch;

namespace Bazaar.Server.AuditAnomaly.KillSwitch;

/// <summary>
/// <see cref="IContainmentPort"/> over the kill switch (doc 15, doc 48 section 5.6 host adapters, PROPOSED). The kill switch stays
/// the one place a stop is engaged or lifted. Agent scope engages the agent stop, which is not partial, so every non-empty action
/// set engages all of it. Global scope engages the global stop (the service already limits that to the owner). Session scope has no
/// stop in the kill switch, so it is refused and the service records a failed containment. Restore of an agent stop is the kill
/// switch's own signed release, which must have been presented for this request; without it nothing is lifted.
/// </summary>
public sealed class KillSwitchContainmentPort(IAgentStop agentStop, KillSwitchEngine engine, AmbientReleaseRequestSource releases) : IContainmentPort
{
    public const string Actor = "system:anomaly";

    public async Task ApplyAsync(ContainmentTarget target, ContainmentActions actions, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(target);
        switch (target.Scope)
        {
            case ContainmentScope.Agent:
                await agentStop.EngageAsync(RequireId(target), Actor, "audit-anomaly containment", ct).ConfigureAwait(false);
                break;
            case ContainmentScope.Global:
                await engine.EngageGlobalAsync(Actor, "audit-anomaly containment", ct).ConfigureAwait(false);
                break;
            default:
                throw new NotSupportedException("The kill switch has no session stop.");
        }
    }

    public async Task RestoreAsync(ContainmentTarget target, ContainmentActions actions, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(target);
        switch (target.Scope)
        {
            case ContainmentScope.Agent:
                {
                    var agent = RequireId(target);
                    var release = releases.For(agent) ?? throw new InvalidOperationException("No signed release was presented for this agent.");
                    var result = await agentStop.ResumeAsync(agent, "audit-anomaly undo", release, ct).ConfigureAwait(false);
                    if (result.Outcome != ContainmentReleaseOutcome.Released)
                        throw new InvalidOperationException("The kill switch did not accept the release.");
                    break;
                }

            case ContainmentScope.Global:
                await engine.ResumeGlobalAsync(Actor, "audit-anomaly undo", ct).ConfigureAwait(false);
                break;
            default:
                throw new NotSupportedException("The kill switch has no session stop.");
        }
    }

    private static string RequireId(ContainmentTarget target) =>
        string.IsNullOrWhiteSpace(target.Id) ? throw new ArgumentException("An agent containment needs an agent id.", nameof(target)) : target.Id;
}
