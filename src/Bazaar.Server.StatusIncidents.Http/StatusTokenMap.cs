using Bazaar.Contracts.StatusIncidents;
using Bazaar.Server.StatusIncidents.Abstractions;

namespace Bazaar.Server.StatusIncidents.Http;

/// <summary>Maps between the wire tokens (<see cref="StatusTokens"/>) and the module's enums.</summary>
internal static class StatusTokenMap
{
    public static string State(ComponentState state) => state switch
    {
        ComponentState.Operational => StatusTokens.Operational,
        ComponentState.Degraded => StatusTokens.Degraded,
        ComponentState.Outage => StatusTokens.Outage,
        _ => StatusTokens.Maintenance,
    };

    public static string Phase(IncidentPhase phase) => phase switch
    {
        IncidentPhase.Investigating => StatusTokens.Investigating,
        IncidentPhase.Identified => StatusTokens.Identified,
        IncidentPhase.Monitoring => StatusTokens.Monitoring,
        _ => StatusTokens.Resolved,
    };

    public static bool TryParsePhase(string? token, out IncidentPhase phase)
    {
        switch (token)
        {
            case StatusTokens.Investigating:
                phase = IncidentPhase.Investigating;
                return true;
            case StatusTokens.Identified:
                phase = IncidentPhase.Identified;
                return true;
            case StatusTokens.Monitoring:
                phase = IncidentPhase.Monitoring;
                return true;
            case StatusTokens.Resolved:
                phase = IncidentPhase.Resolved;
                return true;
            default:
                phase = default;
                return false;
        }
    }

    public static string Origin(IncidentOrigin origin) => origin switch
    {
        IncidentOrigin.Agent => StatusTokens.OriginAgent,
        IncidentOrigin.KodoSuggestion => StatusTokens.OriginKodoSuggestion,
        IncidentOrigin.Policy => StatusTokens.OriginPolicy,
        _ => StatusTokens.OriginUser,
    };
}
