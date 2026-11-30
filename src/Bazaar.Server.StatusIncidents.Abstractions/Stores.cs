namespace Bazaar.Server.StatusIncidents.Abstractions;

/// <summary>Components, their sources, overrides and samples (doc 77 section 16 tables <c>status_component*</c>).</summary>
public interface IStatusComponentStore
{
    ValueTask<IReadOnlyList<StatusComponent>> ListComponentsAsync(CancellationToken ct);

    ValueTask UpsertComponentAsync(StatusComponent component, IReadOnlyList<ComponentSource> sources, CancellationToken ct);

    ValueTask<IReadOnlyList<ComponentSource>> ListSourcesAsync(CancellationToken ct);

    ValueTask<IReadOnlyList<ComponentOverride>> ListOverridesAsync(CancellationToken ct);

    ValueTask<ComponentOverride> AddOverrideAsync(ComponentOverride value, CancellationToken ct);

    /// <summary>Idempotent by component and bucket: the first sample of a bucket wins.</summary>
    ValueTask AppendSampleAsync(ComponentSample sample, CancellationToken ct);

    ValueTask<IReadOnlyList<ComponentSample>> ListSamplesAsync(DateTimeOffset since, CancellationToken ct);

    ValueTask PruneSamplesAsync(DateTimeOffset before, CancellationToken ct);
}

/// <summary>Incidents, their updates and maintenance windows (<c>status_incident*</c>, <c>status_maintenance</c>). Update rows are never deleted.</summary>
public interface IStatusIncidentStore
{
    ValueTask<StatusIncident?> GetIncidentAsync(Guid id, CancellationToken ct);

    ValueTask<IReadOnlyList<StatusIncident>> ListIncidentsAsync(CancellationToken ct);

    ValueTask SaveIncidentAsync(StatusIncident incident, CancellationToken ct);

    /// <summary>Appends a new update revision. A new update takes the next seq; an edit of an unpublished update takes the next revision.</summary>
    ValueTask AppendUpdateAsync(IncidentUpdate update, CancellationToken ct);

    /// <summary>Every revision of every update of the incident, in (seq, revision) order.</summary>
    ValueTask<IReadOnlyList<IncidentUpdate>> ListUpdatesAsync(Guid incidentId, CancellationToken ct);

    /// <summary>Changes only the state of one revision (publish or redact). The text and hash stay as written.</summary>
    ValueTask SetUpdateStateAsync(Guid incidentId, int seq, int revision, UpdateState state, CancellationToken ct);

    ValueTask<StatusMaintenance?> GetMaintenanceAsync(Guid id, CancellationToken ct);

    ValueTask<IReadOnlyList<StatusMaintenance>> ListMaintenanceAsync(CancellationToken ct);

    ValueTask SaveMaintenanceAsync(StatusMaintenance maintenance, CancellationToken ct);
}

/// <summary>Snapshot and sink bookkeeping (<c>status_snapshot</c>, <c>status_sink_state</c>).</summary>
public interface IStatusSnapshotStore
{
    ValueTask SaveSnapshotAsync(SnapshotRecord record, CancellationToken ct);

    ValueTask<SnapshotRecord?> LastSnapshotAsync(CancellationToken ct);

    ValueTask<SinkState?> GetSinkStateAsync(string sinkId, CancellationToken ct);

    ValueTask SaveSinkStateAsync(SinkState state, CancellationToken ct);
}
