namespace Bazaar.Server.Agents.Data;

/// <summary>
/// Starts the onboarding of a freshly hired agent (doc 06, "Onboarding of hired agents", PROPOSED). The hire path calls it once after
/// the agent row exists; the module that owns onboarding implements it. Without an implementation a hired agent stays in
/// <see cref="AgentState.Created"/>.
/// </summary>
public interface IHireOnboarding
{
    /// <summary>
    /// Moves the agent from Created to Onboarding and queues its onboarding wake. Safe to call twice: the second call changes nothing.
    /// Returns false when the agent is not in Created (it is held, already onboarded, or gone).
    /// </summary>
    Task<bool> BeginAsync(Guid agentId, CancellationToken ct = default);
}
