namespace Bazaar.Server.Council.Service;

/// <summary>
/// What a sink learns about a decided vote that is not a membership vote (docs/design/10-council-and-voting.md, site allowlist
/// motion). Carries counts only. Reasoning text never appears here.
/// </summary>
/// <param name="VoteId">The Council vote.</param>
/// <param name="SubjectRef">The motion's subject, for example <c>site:example.org</c>.</param>
/// <param name="Choice">The final choice.</param>
/// <param name="DecidedBy"><c>tally</c> or <c>owner</c>.</param>
/// <param name="FinalCounts">Final choice per voter, counted by choice.</param>
/// <param name="Eligible">The size of the electorate snapshot taken when the vote opened.</param>
/// <param name="DecidedAt">When the vote was decided.</param>
public sealed record DecidedVote(
    Guid VoteId,
    string SubjectRef,
    string Choice,
    string DecidedBy,
    IReadOnlyDictionary<string, int> FinalCounts,
    int Eligible,
    DateTimeOffset DecidedAt);

/// <summary>
/// Receives every decided vote after the decision is recorded. An adapter picks the subjects it owns and ignores the rest.
/// Implementations must be idempotent by <see cref="DecidedVote.VoteId"/>, because a decision can be re-driven. A failing sink is
/// logged and never undoes the decision.
/// </summary>
public interface IDecidedVoteSink
{
    /// <summary>Publishes one decided vote.</summary>
    Task PublishAsync(DecidedVote vote, CancellationToken ct);
}
