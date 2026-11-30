using Bazaar.Contracts.Support;
using Bazaar.Server.StatusIncidents.Abstractions;
using Bazaar.Server.Support.Abstractions;

namespace Bazaar.Server.Support.Http;

/// <summary>Maps between the wire tokens (<see cref="SupportTokens"/>) and the module's enums, and a ticket to its wire row.</summary>
internal static class SupportTokenMap
{
    public static string StatusToken(TicketStatus status) => status switch
    {
        TicketStatus.Open => SupportTokens.Open,
        TicketStatus.InProgress => SupportTokens.InProgress,
        TicketStatus.Resolved => SupportTokens.Resolved,
        _ => SupportTokens.Closed,
    };

    public static bool TryParseStatus(string? token, out TicketStatus status)
    {
        switch (token)
        {
            case SupportTokens.Open:
                status = TicketStatus.Open;
                return true;
            case SupportTokens.InProgress:
                status = TicketStatus.InProgress;
                return true;
            case SupportTokens.Resolved:
                status = TicketStatus.Resolved;
                return true;
            case SupportTokens.Closed:
                status = TicketStatus.Closed;
                return true;
            default:
                status = default;
                return false;
        }
    }

    public static string CategoryToken(TicketCategory category) => category switch
    {
        TicketCategory.Problem => SupportTokens.Problem,
        TicketCategory.Question => SupportTokens.Question,
        TicketCategory.AccessRequest => SupportTokens.AccessRequest,
        TicketCategory.PlatformProblem => SupportTokens.PlatformProblem,
        _ => SupportTokens.Feedback,
    };

    public static bool TryParseCategory(string? token, out TicketCategory category)
    {
        switch (token)
        {
            case SupportTokens.Problem:
                category = TicketCategory.Problem;
                return true;
            case SupportTokens.Question:
                category = TicketCategory.Question;
                return true;
            case SupportTokens.AccessRequest:
                category = TicketCategory.AccessRequest;
                return true;
            case SupportTokens.PlatformProblem:
                category = TicketCategory.PlatformProblem;
                return true;
            case SupportTokens.Feedback:
                category = TicketCategory.Feedback;
                return true;
            default:
                category = default;
                return false;
        }
    }

    /// <summary>The phase of a public incident as the status page words it (the same tokens as the status routes).</summary>
    public static string PhaseToken(IncidentPhase phase) => phase switch
    {
        IncidentPhase.Investigating => "investigating",
        IncidentPhase.Identified => "identified",
        IncidentPhase.Monitoring => "monitoring",
        _ => "resolved",
    };

    public static TicketSummaryDto ToDto(Ticket ticket) => new(
        ticket.Id.Value,
        ticket.Subject,
        CategoryToken(ticket.Category),
        StatusToken(ticket.Status),
        ticket.CreatedBy.ToString(),
        ticket.AssignedTo?.ToString(),
        ticket.CreatedAt,
        ticket.UpdatedAt,
        ticket.AgentOrigin);
}
