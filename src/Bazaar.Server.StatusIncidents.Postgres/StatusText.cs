using Bazaar.Server.StatusIncidents.Abstractions;

namespace Bazaar.Server.StatusIncidents.Postgres;

/// <summary>The text forms the 0001 migration's check constraints allow, and the time and hash helpers the stores share.</summary>
internal static class StatusText
{
    public static string Of(ComponentState v) => v switch
    {
        ComponentState.Operational => "operational",
        ComponentState.Degraded => "degraded",
        ComponentState.Outage => "outage",
        ComponentState.Maintenance => "maintenance",
        _ => throw new ArgumentOutOfRangeException(nameof(v)),
    };

    public static ComponentState ComponentStateOf(string text) => text switch
    {
        "operational" => ComponentState.Operational,
        "degraded" => ComponentState.Degraded,
        "outage" => ComponentState.Outage,
        "maintenance" => ComponentState.Maintenance,
        _ => throw new InvalidOperationException("Unknown component state '" + text + "'."),
    };

    public static string Of(IncidentPhase v) => v switch
    {
        IncidentPhase.Investigating => "investigating",
        IncidentPhase.Identified => "identified",
        IncidentPhase.Monitoring => "monitoring",
        IncidentPhase.Resolved => "resolved",
        _ => throw new ArgumentOutOfRangeException(nameof(v)),
    };

    public static IncidentPhase PhaseOf(string text) => text switch
    {
        "investigating" => IncidentPhase.Investigating,
        "identified" => IncidentPhase.Identified,
        "monitoring" => IncidentPhase.Monitoring,
        "resolved" => IncidentPhase.Resolved,
        _ => throw new InvalidOperationException("Unknown incident phase '" + text + "'."),
    };

    public static string Of(IncidentImpact v) => v switch
    {
        IncidentImpact.Minor => "minor",
        IncidentImpact.Major => "major",
        IncidentImpact.Critical => "critical",
        _ => throw new ArgumentOutOfRangeException(nameof(v)),
    };

    public static IncidentImpact ImpactOf(string text) => text switch
    {
        "minor" => IncidentImpact.Minor,
        "major" => IncidentImpact.Major,
        "critical" => IncidentImpact.Critical,
        _ => throw new InvalidOperationException("Unknown incident impact '" + text + "'."),
    };

    public static string Of(IncidentState v) => v switch
    {
        IncidentState.Draft => "draft",
        IncidentState.Published => "published",
        IncidentState.Resolved => "resolved",
        IncidentState.Retracted => "retracted",
        _ => throw new ArgumentOutOfRangeException(nameof(v)),
    };

    public static IncidentState IncidentStateOf(string text) => text switch
    {
        "draft" => IncidentState.Draft,
        "published" => IncidentState.Published,
        "resolved" => IncidentState.Resolved,
        "retracted" => IncidentState.Retracted,
        _ => throw new InvalidOperationException("Unknown incident state '" + text + "'."),
    };

    public static string Of(IncidentOrigin v) => v switch
    {
        IncidentOrigin.User => "user",
        IncidentOrigin.Agent => "agent",
        IncidentOrigin.KodoSuggestion => "kodo-suggestion",
        IncidentOrigin.Policy => "policy",
        _ => throw new ArgumentOutOfRangeException(nameof(v)),
    };

    public static IncidentOrigin OriginOf(string text) => text switch
    {
        "user" => IncidentOrigin.User,
        "agent" => IncidentOrigin.Agent,
        "kodo-suggestion" => IncidentOrigin.KodoSuggestion,
        "policy" => IncidentOrigin.Policy,
        _ => throw new InvalidOperationException("Unknown incident origin '" + text + "'."),
    };

    public static string Of(UpdateState v) => v switch
    {
        UpdateState.Draft => "draft",
        UpdateState.Published => "published",
        UpdateState.Redacted => "redacted",
        _ => throw new ArgumentOutOfRangeException(nameof(v)),
    };

    public static UpdateState UpdateStateOf(string text) => text switch
    {
        "draft" => UpdateState.Draft,
        "published" => UpdateState.Published,
        "redacted" => UpdateState.Redacted,
        _ => throw new InvalidOperationException("Unknown update state '" + text + "'."),
    };

    public static string Of(MaintenanceState v) => v switch
    {
        MaintenanceState.Draft => "draft",
        MaintenanceState.Published => "published",
        MaintenanceState.Cancelled => "cancelled",
        _ => throw new ArgumentOutOfRangeException(nameof(v)),
    };

    public static MaintenanceState MaintenanceStateOf(string text) => text switch
    {
        "draft" => MaintenanceState.Draft,
        "published" => MaintenanceState.Published,
        "cancelled" => MaintenanceState.Cancelled,
        _ => throw new InvalidOperationException("Unknown maintenance state '" + text + "'."),
    };

    /// <summary>The instant as UTC, kept to the microsecond Postgres stores, so a value read back equals the value written.</summary>
    public static DateTimeOffset Utc(DateTimeOffset value)
    {
        var utc = value.ToUniversalTime();
        return new DateTimeOffset(utc.Ticks - (utc.Ticks % 10), TimeSpan.Zero);
    }

    public static byte[] HashBytes(string hex) => Convert.FromHexString(hex);

    public static string HashHex(byte[] bytes) => Convert.ToHexStringLower(bytes);
}
