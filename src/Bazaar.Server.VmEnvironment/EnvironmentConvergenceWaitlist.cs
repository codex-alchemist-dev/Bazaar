using System.Collections.Concurrent;

namespace Bazaar.Server.VmEnvironment;

/// <summary>
/// The agents waiting to be settled, with the passes each has used. Process-local on purpose: after a restart the worker finds running VMs
/// through the VM directory, and a Stopped VM is not started by a restart (an operator or the idle policy decides that).
/// </summary>
public sealed class EnvironmentConvergenceWaitlist
{
    private readonly ConcurrentDictionary<Guid, int> _passes = new();

    /// <summary>Raised when an agent is added, so the worker runs a pass at once.</summary>
    internal event Action? Added;

    /// <summary>Adds the agent, or resets its pass count.</summary>
    public void Enqueue(Guid agentId)
    {
        _passes[agentId] = 0;
        Added?.Invoke();
    }

    /// <summary>The agents currently waiting.</summary>
    public IReadOnlyCollection<Guid> Pending => [.. _passes.Keys];

    internal int Count => _passes.Count;

    /// <summary>Counts one pass; returns false and removes the agent when it has used <paramref name="maxPasses"/>.</summary>
    internal bool CountPass(Guid agentId, int maxPasses)
    {
        if (!_passes.TryGetValue(agentId, out var used))
            return false;
        if (used + 1 >= maxPasses)
        {
            _passes.TryRemove(agentId, out _);
            return false;
        }

        _passes[agentId] = used + 1;
        return true;
    }

    internal void Remove(Guid agentId) => _passes.TryRemove(agentId, out _);
}
