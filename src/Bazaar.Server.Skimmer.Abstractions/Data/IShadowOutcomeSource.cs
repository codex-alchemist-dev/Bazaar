namespace Bazaar.Server.Skimmer.Data;

/// <summary>A shadow decision whose outcome window has closed, with whether the agent attended the message in the window.</summary>
/// <param name="DecisionId">The <c>wake_decisions</c> row.</param>
/// <param name="AgentId">The agent the decision was for.</param>
/// <param name="Attended">True when the agent replied to or acted on the message within the window.</param>
public sealed record OutcomeCandidate(Guid DecisionId, Guid AgentId, bool Attended);

/// <summary>
/// Finds shadow decisions whose outcome is now known (doc 13, "Measurement": the agent replied to or acted on the message in the
/// window). Only decisions with no <c>outcome</c> label yet are returned. The GC side implements it, since the evidence is in the GC log.
/// </summary>
public interface IShadowOutcomeSource
{
    /// <summary>Up to <paramref name="limit"/> unlabelled shadow decisions of one GC whose message is older than <paramref name="window"/> at <paramref name="now"/>.</summary>
    Task<IReadOnlyList<OutcomeCandidate>> ListDueAsync(Guid gcId, TimeSpan window, DateTimeOffset now, int limit, CancellationToken ct);
}
