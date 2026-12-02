using Bazaar.Server.Skimmer.Promotion;

namespace Bazaar.Server.Gc.Skimmer;

/// <summary>The stand-in while no schedules are registered: every agent's curfew is unknown, so a Skimmer-started wake waits (fail closed).</summary>
public sealed class UnknownCurfewProbe : IAgentCurfewProbe
{
    /// <summary>The shared instance.</summary>
    public static UnknownCurfewProbe Instance { get; } = new();

    /// <inheritdoc />
    public Task<bool?> IsInCurfewAsync(Guid agentId, DateTimeOffset now, CancellationToken ct) => Task.FromResult<bool?>(null);
}
