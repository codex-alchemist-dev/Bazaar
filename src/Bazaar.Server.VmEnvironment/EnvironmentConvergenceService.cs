using Bazaar.Server.VmEnvironment.Abstractions;
using Bazaar.Server.Vms.Abstractions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.VmEnvironment;

/// <summary>
/// The background worker: runs a pass for each queued agent and, every sweep, for each agent that has a Running VM (so a workspace lost to
/// a restart or a mount recovery detach is mounted again). A pass that settles the agent removes it from the queue; one that does not is
/// retried until <see cref="VmEnvironmentOptions.MaxPasses"/>, then logged once and dropped.
/// </summary>
public sealed partial class EnvironmentConvergenceService(
    IAgentEnvironmentConverger converger,
    IAgentVmDirectory directory,
    EnvironmentConvergenceWaitlist queue,
    VmEnvironmentOptions options,
    ILogger<EnvironmentConvergenceService> logger) : BackgroundService
{
    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var wake = new SemaphoreSlim(0);
        queue.Added += () => wake.Release();
        var period = TimeSpan.FromSeconds(options.SweepSeconds);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunOnceAsync(stoppingToken).ConfigureAwait(false);
                await wake.WaitAsync(period, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                LogSweepFailed(logger, ex);
                await Task.Delay(period, stoppingToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>One sweep: queued agents, then agents with running VMs.</summary>
    internal async Task RunOnceAsync(CancellationToken ct)
    {
        var queued = new HashSet<Guid>(await queue.PendingAsync(ct).ConfigureAwait(false));
        var agents = new HashSet<Guid>(queued);
        if (options.MountWorkspace)
        {
            foreach (var running in await directory.ListRunningAsync(ct).ConfigureAwait(false))
                agents.Add(running.AgentId);
        }

        foreach (var agentId in agents)
        {
            var scope = queued.Contains(agentId) ? EnvironmentScope.StartAndMount : EnvironmentScope.MountOnly;
            var result = await converger.ConvergeAsync(agentId, scope, ct).ConfigureAwait(false);
            foreach (var step in result.Steps.Where(s => s.Outcome is EnvironmentStepOutcome.Failed or EnvironmentStepOutcome.MountRefused or EnvironmentStepOutcome.StartRefused))
                LogStep(logger, agentId, step.VmId, step.Os, step.Outcome, step.Message);
            if (!queued.Contains(agentId))
                continue;
            if (result.Settled)
                await queue.RemoveAsync(agentId, ct).ConfigureAwait(false);
            else if (!await queue.CountPassAsync(agentId, options.MaxPasses, ct).ConfigureAwait(false))
                LogGaveUp(logger, agentId, options.MaxPasses);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Agent {AgentId} VM {VmId} ({Os}): {Outcome}: {Message}")]
    private static partial void LogStep(ILogger logger, Guid agentId, Guid vmId, VmGuestOs os, EnvironmentStepOutcome outcome, string message);

    [LoggerMessage(Level = LogLevel.Error, Message = "Agent {AgentId} did not settle after {Passes} passes; its VMs are left as they are.")]
    private static partial void LogGaveUp(ILogger logger, Guid agentId, int passes);

    [LoggerMessage(Level = LogLevel.Error, Message = "The environment convergence sweep failed; it runs again at the next sweep.")]
    private static partial void LogSweepFailed(ILogger logger, Exception exception);
}
