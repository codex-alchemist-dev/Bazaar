using System.Text.Json;
using Bazaar.Contracts.Soul;
using Bazaar.Server.Security.Approvals;
using Cdax.Jobs;

namespace Bazaar.Server.Souls.Retirement;

/// <summary>
/// The <c>souls.vm-retention.sweep</c> job (doc 07 "Retirement"). For one retired agent whose VM disks are held it:
/// <list type="number">
/// <item>asks the owner for a Tier 2 approval to delete the disks (one card per agent and round; a repeat reuses it);</item>
/// <item>on an approved card, confirms the deletion and consumes the card, so it cannot be used twice;</item>
/// <item>on a denied card, keeps the disks and stops (the owner said no);</item>
/// <item>on an expired card, starts the next round with a new card;</item>
/// <item>otherwise releases the disks whose day window has passed, and queues the next sweep while anything is still held.</item>
/// </list>
/// Idempotent: the coordinator never repeats a finished step, and the card is keyed. Without the approval modules the sweep still
/// releases day-window disks; only the owner confirmation is missing.
/// </summary>
public sealed class VmRetentionSweepJobHandler(
    SoulRetirementObserver observer,
    VmRetentionFollowUp followUp,
    TimeProvider clock,
    IOwnerApprovalEnqueuer? approvals = null,
    IApprovalStore? store = null) : IJobHandler
{
    /// <summary>The tool name the owner card records.</summary>
    public const string ApprovalTool = "soul.vm.retire";

    /// <inheritdoc />
    public string Kind => VmRetentionFollowUp.JobKind;

    /// <summary>The key of the owner card for an agent and round.</summary>
    public static string ActionKey(Guid agentId, int round) => $"soul-vm-retire-{agentId:N}-{round}";

    /// <inheritdoc />
    public async Task HandleAsync(JobRecord job, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        var payload = JsonSerializer.Deserialize(job.PayloadJson, VmRetentionJsonContext.Default.VmRetentionPayload)
            ?? throw new InvalidOperationException("The VM retention sweep job has no payload.");
        var subject = new SoulRetirementSubject(payload.SoulId, payload.AgentId);

        var card = await EnsureCardAsync(payload, ct).ConfigureAwait(false);
        if (card is { Status: ApprovalStatus.Denied })
            return;

        if (card is { Status: ApprovalStatus.Approved } approved)
        {
            var confirmed = await observer.ConfirmVmDeletionAsync(subject, ct).ConfigureAwait(false);
            if (!VmRetentionFollowUp.NeedsFollowUp(confirmed))
            {
                await ConsumeAsync(approved, ct).ConfigureAwait(false);
                return;
            }

            await followUp.EnqueueAsync(payload, ct).ConfigureAwait(false);
            return;
        }

        var next = card is { Status: ApprovalStatus.Expired or ApprovalStatus.Consumed } ? payload with { Round = payload.Round + 1 } : payload;
        var report = await observer.ReleaseDueVmDisksAsync(subject, payload.RetiredAt, ct).ConfigureAwait(false);
        if (VmRetentionFollowUp.NeedsFollowUp(report))
            await followUp.EnqueueAsync(next, ct).ConfigureAwait(false);
    }

    /// <summary>Asks for the card (idempotent) and reads it back. Null when the approval modules are not loaded or the ask failed.</summary>
    private async Task<ApprovalRequest?> EnsureCardAsync(VmRetentionPayload payload, CancellationToken ct)
    {
        if (approvals is null || store is null)
            return null;
        try
        {
            var id = await approvals.EnqueueAsync(new OwnerApprovalEnqueueRequest(
                payload.AgentId.ToString("D"),
                ApprovalTool,
                ActionKey(payload.AgentId, payload.Round),
                "Delete the retired agent's VM disks (Windows and Linux). They stay until you approve."), ct).ConfigureAwait(false);
            return await store.GetAsync(id, ct).ConfigureAwait(false);
        }
        catch (OwnerApprovalRateLimitedException)
        {
            // The hourly card cap is used up. The sweep still releases day-window disks, and asks again next time.
            return null;
        }
    }

    private async Task ConsumeAsync(ApprovalRequest approved, CancellationToken ct)
    {
        if (store is null)
            return;
        await store.TryReplaceAsync(
            approved.Id,
            ApprovalStatus.Approved,
            approved with { Status = ApprovalStatus.Consumed, ConsumedAt = clock.GetUtcNow() },
            ct).ConfigureAwait(false);
    }
}
