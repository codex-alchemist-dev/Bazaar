using Bazaar.Contracts.Soul;
using Bazaar.Server.Agents.Data;
using Bazaar.Souls.Abstractions;

namespace Bazaar.Server.Souls.Retirement;

/// <summary>
/// Runs Soul retirement when an agent enters Retired (doc 06 lifecycle; doc 07 "Retirement": revoke Passport entries and tokens).
/// It resolves the agent's Soul before the coordinator ends the binding, then runs the coordinator. An agent with no Soul binding
/// has nothing to retire here. VM disk steps are not requested: disk retention and the two-VM layout are open (see doc 07).
/// </summary>
public sealed class SoulRetirementObserver(ISoulBindings bindings, RetirementCoordinator coordinator) : IAgentLifecycleObserver
{
    /// <inheritdoc />
    public async Task AgentRetiredAsync(Guid agentId, CancellationToken cancellationToken)
    {
        var soul = await bindings.ResolveAsync(agentId, cancellationToken).ConfigureAwait(false);
        if (soul is not { } bound)
            return;
        await coordinator.RetireAsync(new RetirementRequest(new SoulRetirementSubject(bound.SoulId, agentId)), cancellationToken).ConfigureAwait(false);
    }
}
