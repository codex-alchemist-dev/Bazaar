using Bazaar.RyuseiFuda.Orrery;

namespace Bazaar.RyuseiFuda.PlanningRound;

/// <summary>What one pass did.</summary>
public enum PlanningOutcome
{
    /// <summary>No active agent holds the planner role (or it is resting); the pass tries again next time.</summary>
    NoPlanner,

    /// <summary>The planner already has an active, paused or cancelled planning trigger.</summary>
    Present,

    /// <summary>The trigger was created.</summary>
    Created,

    /// <summary>The trigger service refused (a cap, for example); nothing changed.</summary>
    Refused,
}

/// <summary>
/// Keeps one planning trigger for the planner (docs/design/38, "Planning round" [PROPOSED]). A trigger the planner or the owner paused or
/// cancelled is obeyed: the pass never recreates it. Only an expired one is replaced.
/// </summary>
public sealed class PlanningPass(IPlanningWorld world, PlanningOptions options, TimeProvider clock)
{
    /// <summary>Runs one pass.</summary>
    public async Task<PlanningOutcome> RunAsync(CancellationToken ct)
    {
        string[] roles = [options.PlannerRole, .. options.ParticipantRoles];
        var active = await world.ListActiveAgentsAsync(roles, ct).ConfigureAwait(false);
        var planner = active
            .Where(a => string.Equals(a.Role, options.PlannerRole, StringComparison.OrdinalIgnoreCase))
            .OrderBy(a => a.CreatedAt).ThenBy(a => a.AgentId).FirstOrDefault();
        if (planner is null)
        {
            return PlanningOutcome.NoPlanner;
        }

        var states = await world.TriggerStatesAsync(planner.AgentId, PlanningOptions.Purpose, ct).ConfigureAwait(false);
        if (states.Any(s => s is RyuseiTriggerState.Active or RyuseiTriggerState.Paused or RyuseiTriggerState.Cancelled))
        {
            return PlanningOutcome.Present;
        }

        var participants = active
            .Where(a => a.AgentId != planner.AgentId
                && options.ParticipantRoles.Any(r => string.Equals(a.Role, r, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(a => a.CreatedAt).ThenBy(a => a.AgentId)
            .Select(a => a.AgentId).Take(options.MaxParticipants).ToArray();
        return await world.CreateAsync(planner.AgentId, participants, options.Every, PlanningOptions.Purpose, clock.GetUtcNow(), ct).ConfigureAwait(false)
            ? PlanningOutcome.Created
            : PlanningOutcome.Refused;
    }
}
