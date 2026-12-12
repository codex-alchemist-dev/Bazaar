using Bazaar.Server.VmEnvironment.Abstractions;

namespace Bazaar.Server.VmEnvironment;

/// <summary>
/// The agents waiting to be settled. It fronts an <see cref="IEnvironmentWaitlistStore"/>: in memory by default, durable when the
/// Postgres provider replaced the store (doc 16 "Durable wait list"), and wakes the worker when an agent is added.
/// </summary>
public sealed class EnvironmentConvergenceWaitlist(IEnvironmentWaitlistStore store)
{
    /// <summary>Raised when an agent is added, so the worker runs a pass at once.</summary>
    internal event Action? Added;

    /// <summary>Adds the agent, or resets its pass count.</summary>
    public async Task EnqueueAsync(Guid agentId, CancellationToken ct)
    {
        await store.EnqueueAsync(agentId, ct).ConfigureAwait(false);
        Added?.Invoke();
    }

    /// <summary>The agents currently waiting.</summary>
    public Task<IReadOnlyList<Guid>> PendingAsync(CancellationToken ct) => store.ListPendingAsync(ct);

    /// <summary>Counts one pass; returns false and removes the agent when it has used <paramref name="maxPasses"/>.</summary>
    internal Task<bool> CountPassAsync(Guid agentId, int maxPasses, CancellationToken ct) => store.CountPassAsync(agentId, maxPasses, ct);

    internal Task RemoveAsync(Guid agentId, CancellationToken ct) => store.RemoveAsync(agentId, ct);
}
