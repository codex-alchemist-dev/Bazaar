namespace Bazaar.Server.StatusIncidents.Abstractions;

/// <summary>
/// The closed public schema (doc 77 sections 5 and 7.1, <c>bazaar.status/1</c>). The renderer takes only these types, so an internal
/// field cannot leak by accident: there is no member that holds an internal id, a name, a ref or a count.
/// </summary>
public static class PublicSchema
{
    public const string Id = "bazaar.status/1";
}

/// <summary>A public component row. <paramref name="Id"/> is the operator-defined slug.</summary>
public sealed record PublicComponent(string Id, string Name, ComponentState State, string? Reason = null);

/// <summary>Rolling uptime of one component in basis points (10000 = 100.00 percent), or null when there are no samples.</summary>
public sealed record PublicUptime(string ComponentId, int? Permyriad);

/// <summary>One published update of a public incident. A redacted update has <paramref name="Message"/> "[removed]".</summary>
public sealed record PublicIncidentUpdate(IncidentPhase Phase, string Message, DateTimeOffset At, bool Redacted);

/// <summary>A public incident. <paramref name="Id"/> is its own random id, used for feed entry ids.</summary>
public sealed record PublicIncident(
    Guid Id,
    string Title,
    IncidentPhase Phase,
    IncidentImpact Impact,
    DateTimeOffset StartedAt,
    DateTimeOffset? ResolvedAt,
    IReadOnlyList<string> ComponentIds,
    IReadOnlyList<PublicIncidentUpdate> Updates);

/// <summary>A public maintenance window.</summary>
public sealed record PublicMaintenance(Guid Id, string Title, DateTimeOffset StartsAt, DateTimeOffset EndsAt, IReadOnlyList<string> ComponentIds);

/// <summary>The whole public snapshot content.</summary>
public sealed record PublicSnapshot(
    DateTimeOffset GeneratedAt,
    DateTimeOffset ValidUntil,
    string Title,
    string? Footer,
    string? Version,
    int UptimeWindowDays,
    IReadOnlyList<PublicComponent> Components,
    IReadOnlyList<PublicIncident> Incidents,
    IReadOnlyList<PublicMaintenance> Maintenance,
    IReadOnlyList<PublicUptime> Uptime);
