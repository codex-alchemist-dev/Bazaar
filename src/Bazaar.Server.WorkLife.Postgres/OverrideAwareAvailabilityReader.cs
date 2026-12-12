namespace Bazaar.Server.WorkLife.Postgres;

/// <summary>
/// Wraps the Postgres availability reader: an agent that is called in for an open red alert may wake although it is off shift or on a break
/// (docs/design/09, "Red-alert call-in"). VACATION is never overridden and a provider capacity block is never cleared. A draining agent is woken
/// only when <see cref="IDrainWakeAllowance"/> says so (the one wrap-up turn, doc 09 "Home GC and wrap-up turn"). The sources are optional;
/// with neither this reader is not used.
/// </summary>
public sealed class OverrideAwareAvailabilityReader(IAgentAvailabilityReader inner, IAvailabilityOverrides? overrides, IDrainWakeAllowance? drain = null) : IAgentAvailabilityReader, IAgentOwnAvailability
{
    /// <inheritdoc />
    public async ValueTask<AgentWakeAvailability> GetAsync(Guid agentId, CancellationToken ct)
    {
        var own = await inner.GetAsync(agentId, ct).ConfigureAwait(false);
        if (own.CanWake)
        {
            return own;
        }

        if (own.Draining)
        {
            return drain is not null && drain.AllowsDrainWake(agentId) ? AgentWakeAvailability.Available : own;
        }

        if (overrides is null || !overrides.IsCalledIn(agentId))
        {
            return own;
        }

        // Only a plain rest is lifted.
        return own.Reason is "off shift" or "on break" ? AgentWakeAvailability.Available : own;
    }

    /// <inheritdoc />
    public ValueTask<AgentWakeAvailability> GetOwnAsync(Guid agentId, CancellationToken ct) => inner.GetAsync(agentId, ct);
}
