using Cdax.Core;

namespace Bazaar.Server.StatusIncidents.Abstractions;

/// <summary>A public component state (doc 77 section 8.1). <see cref="Maintenance"/> comes from a scheduled window.</summary>
public enum ComponentState
{
    Operational,
    Degraded,
    Outage,
    Maintenance,
}

/// <summary>A state a source reports for one component (doc 77 section 8.2). <see cref="Unknown"/> is shown as degraded, never operational.</summary>
public enum SignalState
{
    Operational,
    Degraded,
    Outage,
    Unknown,
}

/// <summary>The phase of a public incident or one of its updates.</summary>
public enum IncidentPhase
{
    Investigating,
    Identified,
    Monitoring,
    Resolved,
}

/// <summary>The impact of a public incident.</summary>
public enum IncidentImpact
{
    Minor,
    Major,
    Critical,
}

/// <summary>Lifecycle of an incident record (doc 77 section 16).</summary>
public enum IncidentState
{
    Draft,
    Published,
    Resolved,
    Retracted,
}

/// <summary>Where an incident came from (doc 77 section 16 <c>origin</c>).</summary>
public enum IncidentOrigin
{
    User,
    Agent,
    KodoSuggestion,
    Policy,
}

/// <summary>State of one incident update revision. A redacted update keeps its original text in the store and renders as removed.</summary>
public enum UpdateState
{
    Draft,
    Published,
    Redacted,
}

/// <summary>State of a maintenance window.</summary>
public enum MaintenanceState
{
    Draft,
    Published,
    Cancelled,
}

/// <summary>Source kinds of a component (doc 77 section 8.1). References are internal and never published.</summary>
public static class ComponentSourceKinds
{
    public const string KodoCategory = "kodo-category";
    public const string Manual = "manual";
}

/// <summary>An operator-defined public component (<c>status_component</c>).</summary>
public sealed record StatusComponent(string Id, string DisplayName, int SortOrder, bool Enabled = true);

/// <summary>A source feeding one component (<c>status_component_source</c>).</summary>
public sealed record ComponentSource(string ComponentId, string SourceKind, string SourceRef);

/// <summary>One observation from a source. <paramref name="SourceRef"/> is internal.</summary>
public sealed record ComponentSignal(string SourceKind, string SourceRef, SignalState State, DateTimeOffset ObservedAt);

/// <summary>A manual pin of a component (<c>status_component_override</c>), with a reason and an expiry.</summary>
public sealed record ComponentOverride(
    long Id, string ComponentId, ComponentState State, string Reason, Principal Actor, DateTimeOffset ExpiresAt, DateTimeOffset CreatedAt);

/// <summary>One minute-bucket sample of a component (<c>status_component_sample</c>), the source of the uptime figure.</summary>
public sealed record ComponentSample(string ComponentId, DateTimeOffset Bucket, ComponentState State);

/// <summary>A public incident record (<c>status_incident</c>). <paramref name="KodoIncidentRef"/> is internal and never rendered.</summary>
public sealed record StatusIncident(
    Guid Id,
    string Title,
    IncidentPhase Phase,
    IncidentImpact Impact,
    IncidentState State,
    IncidentOrigin Origin,
    string? KodoIncidentRef,
    Principal CreatedBy,
    DateTimeOffset CreatedAt,
    DateTimeOffset? PublishedAt,
    DateTimeOffset? ResolvedAt,
    IReadOnlyList<string> ComponentIds);

/// <summary>One revision of one incident update (<c>status_incident_update</c>). <paramref name="ContentHash"/> is lower-case hex SHA-256 of the message.</summary>
public sealed record IncidentUpdate(
    Guid IncidentId,
    int Seq,
    int Revision,
    IncidentPhase Phase,
    string Message,
    UpdateState State,
    Principal Author,
    DateTimeOffset CreatedAt,
    string ContentHash);

/// <summary>A scheduled maintenance window (<c>status_maintenance</c>).</summary>
public sealed record StatusMaintenance(
    Guid Id,
    string Title,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    IReadOnlyList<string> ComponentIds,
    MaintenanceState State,
    Principal CreatedBy);

/// <summary>A suggestion to open a public incident (doc 77 section 6.2). Carries categories and a fingerprint only, never Kodo text.</summary>
public sealed record IncidentSuggestion(
    string Fingerprint, string KodoIncidentRef, IncidentImpact Severity, IReadOnlyList<string> Categories, bool Resolved);

/// <summary>Per-sink state (<c>status_sink_state</c>).</summary>
public sealed record SinkState(
    string SinkId, Guid? LastBundle, DateTimeOffset? LastSuccessAt, int ConsecutiveFailures, string? LastErrorCode);

/// <summary>One published snapshot (<c>status_snapshot</c>).</summary>
public sealed record SnapshotRecord(
    Guid BundleId, DateTimeOffset GeneratedAt, DateTimeOffset ValidUntil, string ContentHash, byte[]? Signature);
