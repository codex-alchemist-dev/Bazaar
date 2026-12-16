using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Agents.Scheduling;

/// <summary>
/// The hosted wake loop. It runs one <see cref="IAgentScheduler"/> pass when the host starts and then one pass every
/// <see cref="AgentSchedulerOptions.PollInterval"/>, for the life of the host. Registered only when the wake loop is enabled.
/// </summary>
/// <remarks>
/// A pass that is still running when the next tick comes does not hold the loop: the next pass starts anyway, so one slow turn cannot stop every other
/// agent's wake (doc 06, "Slow turns and crashed turns"). The scheduler skips an agent whose turn is still running and keeps the running turns of all
/// passes under one limit; the number of passes in flight is capped at <see cref="AgentSchedulerOptions.MaxConcurrentTurns"/>, and a tick with the cap
/// reached starts no pass. A pass that throws is logged and the loop goes on at the next tick, so a failing pass never stops the host. Stopping the
/// host cancels the passes in flight and waits for them.
/// </remarks>
public sealed partial class AgentSchedulerService(
    IAgentScheduler scheduler,
    AgentSchedulerOptions options,
    TimeProvider time,
    ILogger<AgentSchedulerService> logger) : BackgroundService
{
    private readonly ILogger<AgentSchedulerService> _logger = logger;

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var passes = new List<Task>();
        try
        {
            using var timer = new PeriodicTimer(options.PollInterval, time);
            do
            {
                passes.RemoveAll(static t => t.IsCompleted);
                if (passes.Count < Math.Max(1, options.MaxConcurrentTurns))
                    passes.Add(RunPassAsync(stoppingToken));
            }
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        finally
        {
            try
            {
                await Task.WhenAll(passes).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // The passes were cancelled by the stop.
            }
        }
    }

    /// <summary>Runs one pass. Throws only when the host is stopping.</summary>
    private async Task RunPassAsync(CancellationToken stoppingToken)
    {
        try
        {
            var pass = await scheduler.RunOnceAsync(stoppingToken).ConfigureAwait(false);
            if (pass.AgentsDue > 0 || pass.DueBacklog > 0)
                LogPass(pass.AgentsDue, pass.TurnsStarted, pass.SkippedByGuard, pass.SkippedLeaseNotAcquired, pass.SkippedNothingDue, pass.Errors, pass.DueBacklog, pass.AgentsInFlight);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogPassFailed(ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Agent wake loop: {AgentsDue} agents due, {TurnsStarted} turns started, {SkippedByGuard} skipped by the loop guard, {SkippedLeaseNotAcquired} skipped for a held lease, {SkippedNothingDue} with nothing due, {Errors} errors, {DueBacklog} due agents left for a later pass, {AgentsInFlight} turns running.")]
    private partial void LogPass(int agentsDue, int turnsStarted, int skippedByGuard, int skippedLeaseNotAcquired, int skippedNothingDue, int errors, int dueBacklog, int agentsInFlight);

    [LoggerMessage(Level = LogLevel.Error, Message = "Agent wake loop: a pass failed. The next tick tries again.")]
    private partial void LogPassFailed(Exception ex);
}
