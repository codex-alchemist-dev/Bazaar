using Bazaar.Server.Agents.Scheduling;
using Bazaar.Server.Security.Budgets;

namespace Bazaar.Server.AgentSafety.Budgets;

/// <summary>
/// Keeps an agent whose token quota is used up from being woken (doc 06: quota exhaustion leaves the agent resting and its inbox accumulating).
/// Without it, the wake loop would claim the inbox, start a turn that the runner stops at once, release the inbox and do the same on the next
/// pass. A denied agent keeps its inbox items; the wake loop asks again, and the first pass after a window has room again wakes it. It reads the
/// spend without recording or reporting anything. If the spend cannot be read the wake is denied (fail closed).
/// </summary>
public sealed class TokenBudgetWakeGate(ITokenBudgetService budgets, QuotaStopNotifier? notice = null) : IAsyncAgentWakeGate
{
    /// <inheritdoc />
    public async ValueTask<WakeGateDecision> CheckAsync(Guid agentId, CancellationToken cancellationToken)
    {
        var decision = await budgets.Peek(agentId.ToString("D"), cancellationToken).ConfigureAwait(false);
        if (decision.Allowed)
            return WakeGateDecision.Allow;
        if (notice is not null)
            await notice.NotifyAsync(agentId, decision, cancellationToken).ConfigureAwait(false);
        return decision.Window is { } window
            ? WakeGateDecision.Deny($"the {window.ToString().ToLowerInvariant()} token quota is used up" + TurnTokenBudgetAdapter.RetryText(decision.RetryAfter))
            : WakeGateDecision.Deny("the token quota cannot be read");
    }
}
