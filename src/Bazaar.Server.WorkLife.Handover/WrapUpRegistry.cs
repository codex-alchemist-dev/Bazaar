using System.Collections.Concurrent;
using Bazaar.Server.WorkLife;

namespace Bazaar.Server.WorkLife.Handover;

/// <summary>
/// The agents that may be woken although they are draining, because the drain gate asked for their wrap-up turn (docs/design/09, "Home GC and
/// wrap-up turn"). In memory: the gate re-adopts a wrap-up item that is still pending after a restart.
/// </summary>
public sealed class WrapUpRegistry : IDrainWakeAllowance
{
    private readonly ConcurrentDictionary<Guid, byte> _allowed = new();

    /// <inheritdoc />
    public bool AllowsDrainWake(Guid agentId) => _allowed.ContainsKey(agentId);

    internal void Allow(Guid agentId) => _allowed[agentId] = 0;

    internal void Revoke(Guid agentId) => _allowed.TryRemove(agentId, out _);
}
