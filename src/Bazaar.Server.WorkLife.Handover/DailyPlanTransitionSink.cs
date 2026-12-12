using Bazaar.Server.Presence.Sources.Abstractions;
using Bazaar.Server.WorkLife;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bazaar.Server.WorkLife.Handover;

/// <summary>
/// Posts the daily plan when an agent's shift starts (docs/design/09, "Handover note and daily plan"). It wraps the registered transition
/// sink, so presence still sees every transition, and only the transition into ON_SHIFT by <c>ScheduleStart</c> posts: a break end is not a
/// new shift. A failure here is logged and never reaches the scheduler.
/// </summary>
public sealed class DailyPlanTransitionSink(
    IAvailabilityTransitionSink? inner,
    IHandoverPoster poster,
    HandoverOptions options,
    ILogger<DailyPlanTransitionSink>? logger = null) : IAvailabilityTransitionSink
{
    private readonly ILogger _log = (ILogger?)logger ?? NullLogger.Instance;

    /// <inheritdoc />
    public async ValueTask OnTransitionAsync(Guid agentId, AvailabilityTransition transition, DateTimeOffset at, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(transition);
        if (inner is not null)
        {
            await inner.OnTransitionAsync(agentId, transition, at, ct).ConfigureAwait(false);
        }

        if (!options.Enabled
            || !transition.Applied
            || transition.Snapshot.State != AvailabilityMachineState.OnShift
            || !transition.Snapshot.Reason.StartsWith("ScheduleStart", StringComparison.Ordinal))
        {
            return;
        }

        try
        {
            await poster.PostPlanAsync(agentId, at, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            HandoverLog.PlanFailed(_log, ex, agentId);
        }
    }
}
