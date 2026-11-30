using Bazaar.Server.Council.Service;

namespace Bazaar.Server.Council.Escalation;

/// <summary>
/// The owner's escalation surface as a port (docs/design/10-council-and-voting.md, Escalation): list the escalated votes
/// awaiting the owner, read one, and resolve one. Implemented by the Council component's <c>CouncilEscalationService</c>;
/// the Council HTTP module depends on this port only. Authorisation is the caller's.
/// </summary>
public interface ICouncilEscalation
{
    /// <summary>Lists the votes awaiting the owner, oldest escalation first.</summary>
    Task<IReadOnlyList<EscalatedVote>> ListAwaitingAsync(CancellationToken ct);

    /// <summary>Reads one vote's owner view, or null when it does not exist or is no longer Escalated.</summary>
    Task<EscalatedVote?> ViewAsync(Guid voteId, CancellationToken ct);

    /// <summary>Resolves an escalated vote with a listed option. The caller must already have checked that the principal is the owner.</summary>
    /// <exception cref="CouncilRejectedException">The vote is not escalated, or the choice is not one of its options.</exception>
    /// <exception cref="ConcurrencyException">The vote kept changing under the service; the caller may retry later.</exception>
    Task ResolveAsync(Guid voteId, Guid ownerId, string choice, string? reasoning, CancellationToken ct);
}
