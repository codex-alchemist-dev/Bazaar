using System.Text.Json;
using System.Text.Json.Serialization;
using Bazaar.Contracts.Soul;
using Cdax.Jobs;

namespace Bazaar.Server.Souls.Retirement;

/// <summary>The payload of one <c>souls.vm-retention.sweep</c> job: which retired agent, since when, and which owner card round.</summary>
/// <param name="SoulId">The Soul the agent was retired under.</param>
/// <param name="AgentId">The retired agent.</param>
/// <param name="RetiredAt">When the retirement started. Anchors the day window so reruns do not slide it.</param>
/// <param name="Round">Which owner card this agent is on. A card that expired unanswered starts the next round with a new card.</param>
public sealed record VmRetentionPayload(Guid SoulId, Guid AgentId, DateTimeOffset RetiredAt, int Round = 0);

[JsonSerializable(typeof(VmRetentionPayload))]
internal sealed partial class VmRetentionJsonContext : JsonSerializerContext;

/// <summary>
/// Schedules the follow-up for VM disks that retirement had to hold (doc 07 "Retirement", <c>soul.retirement.vm_retention</c>): a
/// <c>souls.vm-retention.sweep</c> job that asks the owner to confirm deletion and releases day-window disks once their window passes.
/// Without a job store (the Jobs module is not loaded) nothing is scheduled and the owner's confirmation call is the only way out.
/// </summary>
public sealed class VmRetentionFollowUp(IJobStore? jobs, TimeProvider clock, TimeSpan? interval = null)
{
    /// <summary>The <c>job.kind</c> the handler serves.</summary>
    public const string JobKind = "souls.vm-retention.sweep";

    /// <summary>How long after a run the next sweep for the same agent runs, by default.</summary>
    public static readonly TimeSpan DefaultInterval = TimeSpan.FromHours(1);

    /// <summary>True when the report holds work a later run finishes: a deferred (held) or failed step.</summary>
    public static bool NeedsFollowUp(RetirementReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return report.Steps.Any(s => s.Status is RetirementStepStatus.Deferred or RetirementStepStatus.Failed);
    }

    /// <summary>Queues the first sweep when the report still has held steps. Returns whether a job was queued.</summary>
    public Task<bool> ScheduleAsync(RetirementReport report, DateTimeOffset retiredAt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(report);
        return NeedsFollowUp(report)
            ? EnqueueAsync(new VmRetentionPayload(report.SoulId, report.AgentId, retiredAt), cancellationToken)
            : Task.FromResult(false);
    }

    /// <summary>Queues the next sweep for the payload, one interval from now. The dedupe key holds the due time, so each sweep is queued once.</summary>
    public async Task<bool> EnqueueAsync(VmRetentionPayload payload, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (jobs is null)
            return false;
        var runAt = clock.GetUtcNow() + (interval ?? DefaultInterval);
        var key = $"{JobKind}:{payload.AgentId:N}:{payload.Round}:{runAt.ToUnixTimeSeconds()}";
        var json = JsonSerializer.Serialize(payload, VmRetentionJsonContext.Default.VmRetentionPayload);
        return await jobs.EnqueueAsync(JobKind, json, runAt, key, cancellationToken).ConfigureAwait(false) is not null;
    }
}
