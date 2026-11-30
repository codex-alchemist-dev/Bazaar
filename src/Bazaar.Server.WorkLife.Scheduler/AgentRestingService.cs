using Bazaar.Contracts.Gateway;
using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Data;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bazaar.Server.WorkLife.Scheduler;

/// <summary>
/// Keeps each agent's lifecycle in step with its availability (docs/design/06, "Lifecycle": Resting is off-shift, vacation or
/// quota-exhausted; docs/design/09). Three jobs:
/// <list type="number">
/// <item>Gives every agent a schedule: a newly hired agent has none, so it gets the default (doc 09, "Schedule model").</item>
/// <item>Applies the gateway's per-agent capacity facts: blocked until a time, or back (doc 09, "Quota signals").</item>
/// <item>Moves an Active agent that cannot wake to Resting, and a Resting agent that can wake back to Active. Its inbox items are
/// kept the whole time, and the wake loop reads them in its usual order once the agent is Active again.</item>
/// </list>
/// Every dependency but the agent store is optional: a host without the Postgres provider has no reader, and then nothing rests.
/// </summary>
public sealed class AgentRestingService(
    CapacityFeed queue,
    ShiftSchedulerOptions options,
    TimeProvider time,
    IAgentStore? agents = null,
    IAgentAvailabilityReader? availability = null,
    IAgentScheduleProvisioner? provisioner = null,
    IAgentCapacityStore? capacity = null,
    ILogger<AgentRestingService>? logger = null) : BackgroundService
{
    private readonly ILogger _log = (ILogger?)logger ?? NullLogger.Instance;

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Enabled || availability is null || agents is null)
        {
            return;
        }

        try
        {
            await Task.WhenAll(PumpCapacityAsync(stoppingToken), SweepAsync(stoppingToken)).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Stopping.
        }
    }

    /// <summary>Applies one capacity fact to the capacity store, then re-evaluates that agent at once.</summary>
    public async Task ApplyCapacityAsync(AgentCapacityChanged change, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (!Guid.TryParse(change.AgentId, out var agentId))
        {
            return;
        }

        if (capacity is not null)
        {
            if (change.Available)
            {
                await capacity.ClearAsync(agentId, ct).ConfigureAwait(false);
            }
            else
            {
                var until = change.Until ?? time.GetUtcNow() + options.CapacityFallback;
                await capacity.BlockAsync(agentId, until, ReasonOf(change.Reason), ct).ConfigureAwait(false);
            }
        }

        await ReconcileAsync(agentId, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Brings one agent's lifecycle in line with its availability. Returns the state it ends in, or null when the agent is not one
    /// that rests (not found, still being created or onboarded, or retired).
    /// </summary>
    public async Task<AgentState?> ReconcileAsync(Guid agentId, CancellationToken ct)
    {
        if (availability is null || agents is null || await agents.GetAsync(agentId, ct).ConfigureAwait(false) is not { } agent
            || agent.State is not (AgentState.Active or AgentState.Resting))
        {
            return null;
        }

        var now = await availability.GetAsync(agentId, ct).ConfigureAwait(false);
        if (agent.State == AgentState.Active && !now.CanWake && !now.Draining)
        {
            if (await agents.SetStateAsync(agentId, AgentState.Active, AgentState.Resting, ct).ConfigureAwait(false))
            {
                AgentRestingLog.Resting(_log, agentId, now.Reason, now.ResumesAt);
                return AgentState.Resting;
            }
        }
        else if (agent.State == AgentState.Resting && now.CanWake)
        {
            if (await agents.SetStateAsync(agentId, AgentState.Resting, AgentState.Active, ct).ConfigureAwait(false))
            {
                AgentRestingLog.Resumed(_log, agentId);
                return AgentState.Active;
            }
        }

        return agent.State;
    }

    /// <summary>One pass over every agent: provision a missing schedule, then reconcile. A failure for one agent is logged and does not stop the rest.</summary>
    public async Task SweepOnceAsync(CancellationToken ct)
    {
        if (agents is null)
        {
            return;
        }

        foreach (var agentId in await agents.ListIdsAsync(ct).ConfigureAwait(false))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (provisioner is not null && await agents.GetAsync(agentId, ct).ConfigureAwait(false) is { State: not AgentState.Retired })
                {
                    await provisioner.EnsureScheduleAsync(agentId, ct).ConfigureAwait(false);
                }

                await ReconcileAsync(agentId, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
            {
                AgentRestingLog.AgentFailed(_log, ex, agentId);
            }
        }
    }

    private async Task PumpCapacityAsync(CancellationToken ct)
    {
        await foreach (var change in queue.Reader.ReadAllAsync(ct).ConfigureAwait(false))
        {
            try
            {
                await ApplyCapacityAsync(change, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
            {
                AgentRestingLog.CapacityFailed(_log, ex, change.AgentId);
            }
        }
    }

    private async Task SweepAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(options.TickInterval, time);
        do
        {
            try
            {
                await SweepOnceAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
            {
                AgentRestingLog.SweepFailed(_log, ex);
            }
        }
        while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false));
    }

    private static string ReasonOf(QuotaState state) => state switch
    {
        QuotaState.RateLimited => "rate_limited",
        QuotaState.SpendCapped => "spend_capped",
        QuotaState.DailyExhausted => "daily_exhausted",
        QuotaState.Down => "provider_down",
        _ => "capacity_blocked",
    };
}

internal static partial class AgentRestingLog
{
    [LoggerMessage(Level = LogLevel.Information, Message = "Agent {AgentId} is Resting ({Reason}); resumes at {ResumesAt}. Its inbox items stay pending.")]
    public static partial void Resting(ILogger logger, Guid agentId, string? reason, DateTimeOffset? resumesAt);

    [LoggerMessage(Level = LogLevel.Information, Message = "Agent {AgentId} is Active again.")]
    public static partial void Resumed(ILogger logger, Guid agentId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Resting check for agent {AgentId} failed; the sweep goes on.")]
    public static partial void AgentFailed(ILogger logger, Exception exception, Guid agentId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Applying a capacity fact for agent {AgentId} failed.")]
    public static partial void CapacityFailed(ILogger logger, Exception exception, string agentId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A Resting sweep failed; the next one runs on schedule.")]
    public static partial void SweepFailed(ILogger logger, Exception exception);
}
