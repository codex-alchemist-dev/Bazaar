namespace Bazaar.Server.WorkLife.Postgres;

/// <summary>
/// Wraps the Postgres availability reader: an agent that is called in for an open red alert may wake although it is off shift or on a break
/// (docs/design/09, "Red-alert call-in"). VACATION is never overridden, a provider capacity block is never cleared, and draining is left alone.
/// The override source is <see cref="IAvailabilityOverrides"/>; without one this reader is not used.
/// </summary>
public sealed class OverrideAwareAvailabilityReader(IAgentAvailabilityReader inner, IAvailabilityOverrides overrides) : IAgentAvailabilityReader, IAgentOwnAvailability
{
    /// <inheritdoc />
    public async ValueTask<AgentWakeAvailability> GetAsync(Guid agentId, CancellationToken ct)
    {
        var own = await inner.GetAsync(agentId, ct).ConfigureAwait(false);
        if (own.CanWake || own.Draining || !overrides.IsCalledIn(agentId))
        {
            return own;
        }

        // Only a plain rest is lifted.
        return own.Reason is "off shift" or "on break" ? AgentWakeAvailability.Available : own;
    }

    /// <inheritdoc />
    public ValueTask<AgentWakeAvailability> GetOwnAsync(Guid agentId, CancellationToken ct) => inner.GetAsync(agentId, ct);
}
