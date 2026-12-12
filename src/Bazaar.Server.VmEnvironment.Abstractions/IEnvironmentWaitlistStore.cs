namespace Bazaar.Server.VmEnvironment.Abstractions;

/// <summary>
/// Where the environment convergence worker keeps the agents still waiting to be settled, with the passes each has used (doc 16
/// "Environment convergence", "Durable wait list"). The shipped default is in memory; a provider module replaces it with a durable store,
/// so a restart finds the agents whose VMs were never started or never got their workspace.
/// </summary>
public interface IEnvironmentWaitlistStore
{
    /// <summary>Adds the agent, or resets its pass count to zero.</summary>
    Task EnqueueAsync(Guid agentId, CancellationToken ct);

    /// <summary>The agents currently waiting, oldest first.</summary>
    Task<IReadOnlyList<Guid>> ListPendingAsync(CancellationToken ct);

    /// <summary>
    /// Counts one pass for the agent. Returns true while the agent has passes left; returns false and removes the agent when it has used
    /// <paramref name="maxPasses"/> (or was not waiting).
    /// </summary>
    Task<bool> CountPassAsync(Guid agentId, int maxPasses, CancellationToken ct);

    /// <summary>Removes the agent. Removing an agent that is not waiting is not an error.</summary>
    Task RemoveAsync(Guid agentId, CancellationToken ct);
}
