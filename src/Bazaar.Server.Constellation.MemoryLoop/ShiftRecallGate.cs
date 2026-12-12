using System.Collections.Concurrent;

namespace Bazaar.Server.Constellation.MemoryLoop;

/// <summary>
/// Says which agent's next turn is its first after rest (docs/design/08-memory-system.md section 7.1 item 6). An agent is armed when it enters
/// ON_SHIFT, and an agent this process has not seen yet is armed for its first turn after a server start. <see cref="TryConsume"/> answers true once
/// per arming.
/// </summary>
public sealed class ShiftRecallGate
{
    private readonly ConcurrentDictionary<Guid, bool> _armed = new();

    /// <summary>Arms the agent: its next turn is the first after rest.</summary>
    public void Arm(Guid agentId) => _armed[agentId] = true;

    /// <summary>True once for an armed agent, and once for an agent not seen since the server started.</summary>
    public bool TryConsume(Guid agentId)
    {
        if (_armed.TryAdd(agentId, false))
        {
            return true;
        }

        return _armed.TryUpdate(agentId, false, true);
    }
}
