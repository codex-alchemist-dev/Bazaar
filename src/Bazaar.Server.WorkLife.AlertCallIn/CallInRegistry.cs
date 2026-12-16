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

    private readonly ConcurrentDictionary<Guid, byte> _skipNoted = new(); // alerts whose "nobody to call" note is already written

    /// <summary>True the first time it is asked for an alert, so the skipped note is written once per alert (doc 09).</summary>
    internal bool FirstSkip(Guid alertId) => _skipNoted.TryAdd(alertId, 0);

    /// <summary>Forgets the skip marker of every alert not in <paramref name="openAlerts"/>.</summary>
    internal void PruneSkips(IReadOnlySet<Guid> openAlerts)
    {
        foreach (var id in _skipNoted.Keys.Where(id => !openAlerts.Contains(id)))
        {
            _skipNoted.TryRemove(id, out _);
        }
    }

    private readonly ConcurrentDictionary<Guid, History> _history = new(); // alert id -> the first call-in, until the alert closes

    internal void NoteFirst(Guid alertId, Guid agentId, string reason, DateTimeOffset at) => _history.TryAdd(alertId, new History(agentId, reason, at));

    /// <summary>The first call-in of an alert that has had exactly one, or null.</summary>
    internal History? FirstOnly(Guid alertId) => _history.TryGetValue(alertId, out var h) && !h.SecondDone ? h : null;

    /// <summary>Marks the second call-in (or its refusal) done, so there is never a third.</summary>
    internal void MarkSecondDone(Guid alertId)
    {
        if (_history.TryGetValue(alertId, out var h))
        {
            h.SecondDone = true;
        }
    }

    /// <summary>Forgets the history of every alert not in <paramref name="openAlerts"/>.</summary>
    internal void PruneHistory(IReadOnlySet<Guid> openAlerts)
    {
        foreach (var id in _history.Keys.Where(id => !openAlerts.Contains(id)))
        {
            _history.TryRemove(id, out _);
        }
    }

    internal bool Has(Guid alertId) => _byAlert.ContainsKey(alertId);

    internal sealed class History(Guid agentId, string reason, DateTimeOffset at)
    {
        public Guid AgentId { get; } = agentId;

        public string Reason { get; } = reason;

        public DateTimeOffset At { get; } = at;

        public bool SecondDone { get; set; }
    }

    private sealed class Entry(Guid agentId)
    {
        public Guid AgentId { get; } = agentId;

        public bool Quiet { get; set; }
    }
}
