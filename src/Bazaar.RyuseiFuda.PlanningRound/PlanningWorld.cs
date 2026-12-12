using Bazaar.RyuseiFuda.Orrery;
using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Data;
using Cdax.Settings;

namespace Bazaar.RyuseiFuda.PlanningRound;

/// <summary>The production <see cref="IPlanningWorld"/>: agents through <see cref="IAgentStore"/>, triggers through the Ryusei trigger service and store.</summary>
public sealed class PlanningWorld(
    IAgentStore agents,
    IRyuseiTriggerStore triggers,
    IRyuseiAgentDirectory directory,
    RyuseiTriggerService service,
    ISettingStore? settings = null) : IPlanningWorld
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<PlannerCandidate>> ListActiveAgentsAsync(IReadOnlyCollection<string> roles, CancellationToken ct)
    {
        var result = new List<PlannerCandidate>();
        foreach (var listing in await agents.ListActiveAgentsAsync(ct).ConfigureAwait(false))
        {
            if (!roles.Any(r => string.Equals(listing.Role, r, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            if (await agents.GetAsync(listing.AgentId, ct).ConfigureAwait(false) is { State: AgentState.Active } record)
            {
                result.Add(new PlannerCandidate(record.AgentId, record.CreatedAt, listing.Role));
            }
        }

        return result;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<RyuseiTriggerState>> TriggerStatesAsync(Guid agentId, string purpose, CancellationToken ct) =>
        [.. (await triggers.ListByTargetAgentAsync(agentId, ct).ConfigureAwait(false))
            .Where(t => string.Equals(t.Purpose, purpose, StringComparison.Ordinal))
            .Select(t => t.State)];

    /// <inheritdoc />
    public async Task<bool> CreateAsync(Guid plannerId, IReadOnlyList<Guid> participantIds, TimeSpan every, string purpose, DateTimeOffset now, CancellationToken ct)
    {
        Guid[] ids = [plannerId, .. participantIds];
        var lookup = await directory.ResolveAsync(plannerId, ids, ct).ConfigureAwait(false);
        if (lookup.Caller is not { ProjectId: { } projectId } caller
            || lookup.TargetsFor([plannerId]) is not { } targets
            || lookup.TargetsFor([.. participantIds]) is not { } members)
        {
            return false;
        }

        // Targeting a coworker follows the operator's ryusei.coworker_triggers (doc 38, Authority), read on each pass.
        var coworker = settings is null
            ? RyuseiCoworkerTriggers.Allowed
            : await settings.GetAsync(RyuseiSettings.CoworkerTriggers, projectId.ToString(), ct).ConfigureAwait(false);

        var result = await service.CreateAsync(
            caller, projectId, targets, RyuseiTriggerKind.Interval, new RyuseiIntervalTriggerSpec(every, now), purpose,
            taskId: null, attachGcId: null, RyuseiPingMode.NewGc, chainDepth: 0, now, coworker: coworker, members: members, ct: ct).ConfigureAwait(false);
        return result.IsOk;
    }
}
