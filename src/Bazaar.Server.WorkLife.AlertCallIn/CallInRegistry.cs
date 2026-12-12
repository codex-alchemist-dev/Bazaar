using System.Collections.Concurrent;

namespace Bazaar.Server.WorkLife.AlertCallIn;

/// <summary>The agents currently called in, by alert. In memory: the pass re-adopts a call-in whose wake is still pending after a restart.</summary>
public sealed class CallInRegistry : IAvailabilityOverrides
{
    private readonly ConcurrentDictionary<Guid, Entry> _byAlert = new(); // alert id -> call-in

    /// <inheritdoc />
    public bool IsCalledIn(Guid agentId) => _byAlert.Values.Any(e => e.AgentId == agentId);

    internal void Add(Guid alertId, Guid agentId) => _byAlert[alertId] = new Entry(agentId);

    internal bool Remove(Guid alertId) => _byAlert.TryRemove(alertId, out _);

    /// <summary>Marks the call-in quiet (wake not pending, no live turn). True when the previous pass saw it quiet too, so one gap between claim and lease never releases.</summary>
    internal bool MarkQuiet(Guid alertId, bool quiet)
    {
        if (!_byAlert.TryGetValue(alertId, out var e))
        {
            return false;
        }

        var was = e.Quiet;
        e.Quiet = quiet;
        return quiet && was;
    }

    internal IReadOnlyList<KeyValuePair<Guid, Guid>> Snapshot() => [.. _byAlert.Select(kv => KeyValuePair.Create(kv.Key, kv.Value.AgentId))];

    internal bool Has(Guid alertId) => _byAlert.ContainsKey(alertId);

    private sealed class Entry(Guid agentId)
    {
        public Guid AgentId { get; } = agentId;

        public bool Quiet { get; set; }
    }
}
