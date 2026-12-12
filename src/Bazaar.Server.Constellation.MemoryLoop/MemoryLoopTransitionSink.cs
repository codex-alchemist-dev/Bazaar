using Bazaar.Server.Presence.Sources.Abstractions;
using Bazaar.Server.WorkLife;

namespace Bazaar.Server.Constellation.MemoryLoop;

/// <summary>
/// The memory loop's hook on the availability cycle (docs/design/08-memory-system.md section 7.1, docs/design/09 "Memory loop hook"). It wraps the
/// registered transition sink, forwards every transition to it first, and then does two things, neither of which can fail the scheduler. The
/// applied <c>drain complete</c> transition into BREAK, OFF or VACATION (the wrap-up turn has run or timed out and the handover note is posted)
/// queues the agent's consolidation, when that is switched on. An applied transition into ON_SHIFT by a schedule start, a break end or an owner
/// emergency arms the shift-start recall for the agent's next turn.
/// </summary>
public sealed class MemoryLoopTransitionSink(
    IAvailabilityTransitionSink? inner,
    MemoryLoopJobs queue,
    ShiftRecallGate gate,
    MemoryLoopOptions options) : IAvailabilityTransitionSink
{
    internal const string DrainCompleteReason = "drain complete";

    /// <inheritdoc />
    public async ValueTask OnTransitionAsync(Guid agentId, AvailabilityTransition transition, DateTimeOffset at, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(transition);
        if (inner is not null)
        {
            await inner.OnTransitionAsync(agentId, transition, at, ct).ConfigureAwait(false);
        }

        if (!transition.Applied)
        {
            return;
        }

        var snapshot = transition.Snapshot;
        if ((options.ConsolidationEnabled || options.DreamingEnabled)
            && snapshot.Reason == DrainCompleteReason
            && snapshot.State is AvailabilityMachineState.Break or AvailabilityMachineState.Off or AvailabilityMachineState.Vacation)
        {
            if (!queue.TryEnqueue(agentId))
            {
                // Already queued, or the queue is full: either way the next rest picks the backlog up.
            }

            return;
        }

        if (options.RecallEnabled
            && snapshot.State == AvailabilityMachineState.OnShift
            && (snapshot.Reason.EndsWith(": on shift", StringComparison.Ordinal) || snapshot.Reason == "owner emergency"))
        {
            gate.Arm(agentId);
        }
    }
}
