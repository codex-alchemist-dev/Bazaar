using Bazaar.Server.Skimmer.Promotion;
using Bazaar.Server.WorkLife;
using Bazaar.Server.WorkLife.Scheduler.Abstractions;

namespace Bazaar.Server.Gc.Skimmer;

/// <summary>
/// Answers "is this agent in its curfew" from the schedules doc 09 owns (<see cref="IAgentScheduleSource"/>), evaluated by the same
/// <see cref="ScheduleEvaluator"/> the wake loop's availability uses, so the Skimmer and the loop agree on what a curfew is. Schedules are cached
/// for a short time so a busy consumer does not re-read every agent's schedule for each message. An agent with no readable schedule is
/// "unknown" (null), and the caller treats unknown as in curfew.
/// </summary>
public sealed class ScheduleCurfewProbe(IAgentScheduleSource source, TimeProvider? time = null, TimeSpan? cacheFor = null) : IAgentCurfewProbe
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly TimeSpan _cacheFor = cacheFor ?? TimeSpan.FromSeconds(30);
    private readonly Lock _gate = new();
    private DateTimeOffset _loadedAt = DateTimeOffset.MinValue;
    private IReadOnlyDictionary<Guid, AgentShiftEntry> _entries = new Dictionary<Guid, AgentShiftEntry>();

    /// <inheritdoc />
    public async Task<bool?> IsInCurfewAsync(Guid agentId, DateTimeOffset now, CancellationToken ct)
    {
        var entries = await LoadAsync(ct).ConfigureAwait(false);
        if (!entries.TryGetValue(agentId, out var entry))
        {
            return null;
        }

        var window = ScheduleEvaluator.Evaluate(entry.Schedule, entry.Events, now);
        return window.State == AvailabilityState.Off && window.Reason == "curfew";
    }

    private async Task<IReadOnlyDictionary<Guid, AgentShiftEntry>> LoadAsync(CancellationToken ct)
    {
        var now = _time.GetUtcNow();
        lock (_gate)
        {
            if (now - _loadedAt < _cacheFor)
            {
                return _entries;
            }
        }

        var list = await source.ListAsync(ct).ConfigureAwait(false);
        var map = list.ToDictionary(e => e.AgentId);
        lock (_gate)
        {
            _entries = map;
            _loadedAt = now;
        }

        return map;
    }
}
