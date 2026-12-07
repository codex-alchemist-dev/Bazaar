using Bazaar.InstalledModules;

namespace Bazaar.ModuleRebuild;

/// <summary>What one pass of <see cref="ModuleRebuildRunner.RunOnceAsync"/> did.</summary>
public enum RebuildPass
{
    /// <summary>Nothing was queued.</summary>
    Idle,

    /// <summary>The server swapped to the new build and the clients were rebuilt.</summary>
    Succeeded,

    /// <summary>The job is waiting for the owner's signing approval and was put back in the queue; it runs again on a later pass.</summary>
    Waiting,

    /// <summary>A job ended as failed. The summary says where; the active server build is unchanged unless the summary says it swapped.</summary>
    Failed,
}

/// <summary>
/// Carries a committed module selection through to a running system (BAZAAR-COMPONENTS section 3): claim a job, refuse while the incident
/// freeze holds, get the owner's signing approval when one is wired, build the server for the module set, stage it in the inactive slot and swap, then rebuild the clients. Every step is
/// a port, so nothing here knows how the build, the signing or the publishing works. Uninstall keeps data: nothing here deletes any.
/// </summary>
public sealed class ModuleRebuildRunner(
    IRebuildSource queue,
    IServerBuildProducer producer,
    IServerSlotApply apply,
    IClientRebuild clients,
    IInstalledModulesGate? freeze = null,
    IRebuildSigningApproval? approval = null,
    TimeSpan? heartbeatInterval = null)
{
    /// <summary>How often a running job renews its claim when no interval is set (the queue's lease is 10 minutes by default).</summary>
    public static readonly TimeSpan DefaultHeartbeatInterval = TimeSpan.FromMinutes(1);

    /// <summary>The summary recorded when the claim was lost mid-run (another host reclaimed the job after its lease expired).</summary>
    public const string LeaseLostSummary = "stopped: the lease was lost (the job was reclaimed); nothing more was done by this host";

    private readonly TimeSpan _heartbeat = heartbeatInterval is { } h && h > TimeSpan.Zero ? h : DefaultHeartbeatInterval;

    /// <summary>The summary recorded when the owner's signing approval is not given yet.</summary>
    public const string ApprovalPendingSummary = "owner approval pending: approve the signing request and the rebuild runs by itself; nothing built, staged or published yet";

    /// <summary>The reason code recorded when the incident freeze holds.</summary>
    public const string FrozenCode = "kodo_incident_freeze";

    /// <summary>Handles at most one queued job.</summary>
    public async Task<RebuildPass> RunOnceAsync(CancellationToken ct = default)
    {
        var job = await queue.ClaimNextAsync(ct).ConfigureAwait(false);
        if (job is null)
        {
            return RebuildPass.Idle;
        }

        // The claim carries a lease; keep renewing it while the job runs, and stop the work if the claim is gone.
        using var work = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var leaseLost = false;
        var beat = HeartbeatLoopAsync(job.BuildId, work, () => leaseLost = true);
        try
        {
            return await RunJobAsync(job, work.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (leaseLost && !ct.IsCancellationRequested)
        {
            return await EndAsync(job, false, LeaseLostSummary, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return await EndAsync(job, false, StoppedSummary(ex), ct).ConfigureAwait(false);
        }
        finally
        {
            await work.CancelAsync().ConfigureAwait(false);
            await beat.ConfigureAwait(false);
        }
    }

    /// <summary>The recorded reason for an unexpected stop: the exception type and its message (bounded), never a stack or inner data, so the report says why without leaking internals.</summary>
    internal static string StoppedSummary(Exception ex)
    {
        var message = ex.Message.ReplaceLineEndings(" ").Trim();
        if (message.Length > 300)
        {
            message = message[..300];
        }

        return message.Length == 0 ? "stopped: " + ex.GetType().Name : "stopped: " + ex.GetType().Name + ": " + message;
    }

    private async Task HeartbeatLoopAsync(string buildId, CancellationTokenSource work, Action onLost)
    {
        using var timer = new PeriodicTimer(_heartbeat);
        try
        {
            while (await timer.WaitForNextTickAsync(work.Token).ConfigureAwait(false))
            {
                bool held;
                try
                {
                    held = await queue.HeartbeatAsync(buildId, work.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // A queue outage: the lease still has time left, so try again on the next tick.
                    continue;
                }

                if (!held)
                {
                    onLost();
                    await work.CancelAsync().ConfigureAwait(false);
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The job ended.
        }
    }

    private async Task<RebuildPass> RunJobAsync(RebuildRequest job, CancellationToken ct)
    {
        if (freeze?.Refusal() is { } held)
        {
            return await EndAsync(job, false, $"not started: {held}", ct).ConfigureAwait(false);
        }

        if (approval is not null)
        {
            switch (await approval.RequestAsync(job, ct).ConfigureAwait(false))
            {
                case RebuildApproval.Approved:
                    break;
                case RebuildApproval.Denied:
                    return await EndAsync(job, false, "owner approval denied or expired; nothing built, staged or published", ct).ConfigureAwait(false);
                default:
                    // Failing the job here would make the owner's later approval useless: a failed revision is never retried. Put it back instead.
                    return await queue.ReleaseAsync(job.BuildId, ApprovalPendingSummary, ct).ConfigureAwait(false)
                        ? RebuildPass.Waiting
                        : await EndAsync(job, false, ApprovalPendingSummary, ct).ConfigureAwait(false);
            }
        }

        var build = await producer.BuildAsync(job, ct).ConfigureAwait(false);
        var applied = await apply.ApplyAsync(build, ct).ConfigureAwait(false);
        if (!applied.Promoted)
        {
            return await EndAsync(job, false, $"server not swapped ({applied.Outcome}{Suffix(applied.Reason)}); clients not rebuilt", ct).ConfigureAwait(false);
        }

        var rebuilt = await clients.RebuildAsync(job, ct).ConfigureAwait(false);
        return rebuilt.Succeeded
            ? await EndAsync(job, true, $"server swapped; {rebuilt.Summary}", ct).ConfigureAwait(false)
            : await EndAsync(job, false, $"server swapped; clients failed: {rebuilt.Summary}", ct).ConfigureAwait(false);
    }

    private async Task<RebuildPass> EndAsync(RebuildRequest job, bool succeeded, string summary, CancellationToken ct)
    {
        await queue.CompleteAsync(job.BuildId, succeeded, summary, ct).ConfigureAwait(false);
        return succeeded ? RebuildPass.Succeeded : RebuildPass.Failed;
    }

    private static string Suffix(string? reason) => reason is null ? "" : ": " + reason;
}
