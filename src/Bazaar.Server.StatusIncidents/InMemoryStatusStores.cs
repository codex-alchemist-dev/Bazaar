using Bazaar.Server.StatusIncidents.Abstractions;

namespace Bazaar.Server.StatusIncidents;

/// <summary>
/// In-memory <see cref="IStatusComponentStore"/>. The Postgres store is a separate provider over the SQL in
/// <c>Sql/components/status_incidents/</c>; until it is bound this store is the default, so a restart loses state (the local cache
/// of doc 77 section 7.4 keeps the last bundle and the edit journal).
/// </summary>
public sealed class InMemoryStatusComponentStore : IStatusComponentStore
{
    private readonly object _gate = new();
    private readonly Dictionary<string, StatusComponent> _components = new(StringComparer.Ordinal);
    private readonly List<ComponentSource> _sources = [];
    private readonly List<ComponentOverride> _overrides = [];
    private readonly Dictionary<(string Component, DateTimeOffset Bucket), ComponentSample> _samples = [];
    private long _nextOverride;

    public ValueTask<IReadOnlyList<StatusComponent>> ListComponentsAsync(CancellationToken ct)
    {
        lock (_gate)
        {
            return ValueTask.FromResult<IReadOnlyList<StatusComponent>>([.. _components.Values.OrderBy(c => c.SortOrder).ThenBy(c => c.Id, StringComparer.Ordinal)]);
        }
    }

    public ValueTask UpsertComponentAsync(StatusComponent component, IReadOnlyList<ComponentSource> sources, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(component);
        ArgumentNullException.ThrowIfNull(sources);
        lock (_gate)
        {
            _components[component.Id] = component;
            _sources.RemoveAll(s => s.ComponentId == component.Id);
            _sources.AddRange(sources.Where(s => s.ComponentId == component.Id));
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask<IReadOnlyList<ComponentSource>> ListSourcesAsync(CancellationToken ct)
    {
        lock (_gate)
        {
            return ValueTask.FromResult<IReadOnlyList<ComponentSource>>([.. _sources]);
        }
    }

    public ValueTask<IReadOnlyList<ComponentOverride>> ListOverridesAsync(CancellationToken ct)
    {
        lock (_gate)
        {
            return ValueTask.FromResult<IReadOnlyList<ComponentOverride>>([.. _overrides]);
        }
    }

    public ValueTask<ComponentOverride> AddOverrideAsync(ComponentOverride value, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(value);
        lock (_gate)
        {
            var stored = value with { Id = ++_nextOverride };
            _overrides.Add(stored);
            return ValueTask.FromResult(stored);
        }
    }

    public ValueTask AppendSampleAsync(ComponentSample sample, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(sample);
        lock (_gate)
        {
            _samples.TryAdd((sample.ComponentId, sample.Bucket), sample);
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask<IReadOnlyList<ComponentSample>> ListSamplesAsync(DateTimeOffset since, CancellationToken ct)
    {
        lock (_gate)
        {
            return ValueTask.FromResult<IReadOnlyList<ComponentSample>>([.. _samples.Values.Where(s => s.Bucket >= since).OrderBy(s => s.Bucket)]);
        }
    }

    public ValueTask PruneSamplesAsync(DateTimeOffset before, CancellationToken ct)
    {
        lock (_gate)
        {
            foreach (var key in _samples.Keys.Where(k => k.Bucket < before).ToList())
            {
                _samples.Remove(key);
            }
        }

        return ValueTask.CompletedTask;
    }
}

/// <summary>In-memory <see cref="IStatusIncidentStore"/>. Update rows are never deleted, only their state changes.</summary>
public sealed class InMemoryStatusIncidentStore : IStatusIncidentStore
{
    private readonly object _gate = new();
    private readonly Dictionary<Guid, StatusIncident> _incidents = [];
    private readonly List<IncidentUpdate> _updates = [];
    private readonly Dictionary<Guid, StatusMaintenance> _maintenance = [];

    public ValueTask<StatusIncident?> GetIncidentAsync(Guid id, CancellationToken ct)
    {
        lock (_gate)
        {
            return ValueTask.FromResult(_incidents.GetValueOrDefault(id));
        }
    }

    public ValueTask<IReadOnlyList<StatusIncident>> ListIncidentsAsync(CancellationToken ct)
    {
        lock (_gate)
        {
            return ValueTask.FromResult<IReadOnlyList<StatusIncident>>([.. _incidents.Values.OrderBy(i => i.CreatedAt)]);
        }
    }

    public ValueTask SaveIncidentAsync(StatusIncident incident, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(incident);
        lock (_gate)
        {
            _incidents[incident.Id] = incident;
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask AppendUpdateAsync(IncidentUpdate update, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(update);
        lock (_gate)
        {
            if (_updates.Any(u => u.IncidentId == update.IncidentId && u.Seq == update.Seq && u.Revision == update.Revision))
            {
                throw new InvalidOperationException("An update revision is append-only and already exists.");
            }

            _updates.Add(update);
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask<IReadOnlyList<IncidentUpdate>> ListUpdatesAsync(Guid incidentId, CancellationToken ct)
    {
        lock (_gate)
        {
            return ValueTask.FromResult<IReadOnlyList<IncidentUpdate>>(
                [.. _updates.Where(u => u.IncidentId == incidentId).OrderBy(u => u.Seq).ThenBy(u => u.Revision)]);
        }
    }

    public ValueTask SetUpdateStateAsync(Guid incidentId, int seq, int revision, UpdateState state, CancellationToken ct)
    {
        lock (_gate)
        {
            var index = _updates.FindIndex(u => u.IncidentId == incidentId && u.Seq == seq && u.Revision == revision);
            if (index < 0)
            {
                throw new KeyNotFoundException("No such update revision.");
            }

            _updates[index] = _updates[index] with { State = state };
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask<StatusMaintenance?> GetMaintenanceAsync(Guid id, CancellationToken ct)
    {
        lock (_gate)
        {
            return ValueTask.FromResult(_maintenance.GetValueOrDefault(id));
        }
    }

    public ValueTask<IReadOnlyList<StatusMaintenance>> ListMaintenanceAsync(CancellationToken ct)
    {
        lock (_gate)
        {
            return ValueTask.FromResult<IReadOnlyList<StatusMaintenance>>([.. _maintenance.Values.OrderBy(m => m.StartsAt)]);
        }
    }

    public ValueTask SaveMaintenanceAsync(StatusMaintenance maintenance, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(maintenance);
        lock (_gate)
        {
            _maintenance[maintenance.Id] = maintenance;
        }

        return ValueTask.CompletedTask;
    }
}

/// <summary>In-memory <see cref="IStatusSnapshotStore"/>.</summary>
public sealed class InMemoryStatusSnapshotStore : IStatusSnapshotStore
{
    private readonly object _gate = new();
    private readonly Dictionary<string, SinkState> _sinks = new(StringComparer.Ordinal);
    private SnapshotRecord? _last;

    public ValueTask SaveSnapshotAsync(SnapshotRecord record, CancellationToken ct)
    {
        lock (_gate)
        {
            _last = record;
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask<SnapshotRecord?> LastSnapshotAsync(CancellationToken ct)
    {
        lock (_gate)
        {
            return ValueTask.FromResult(_last);
        }
    }

    public ValueTask<SinkState?> GetSinkStateAsync(string sinkId, CancellationToken ct)
    {
        lock (_gate)
        {
            return ValueTask.FromResult(_sinks.GetValueOrDefault(sinkId));
        }
    }

    public ValueTask SaveSinkStateAsync(SinkState state, CancellationToken ct)
    {
        lock (_gate)
        {
            _sinks[state.SinkId] = state;
        }

        return ValueTask.CompletedTask;
    }
}
