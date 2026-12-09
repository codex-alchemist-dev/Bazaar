namespace Bazaar.Client.RyuseiFuda.Board;

/// <summary>
/// Reads the acceptance criteria and passes of a board (doc 12, Acceptance contract [PROPOSED]). The head supplies the implementation.
/// The pane only reads: it never sets a pass, which only the server verifier or a named reviewer can do.
/// </summary>
public interface IKanbanCriteriaClient
{
    /// <summary>Every criterion of the board's cards, grouped by card. A lost connection or a denied principal is thrown.</summary>
    Task<CriteriaListResult> ListAsync(Guid projectId, CancellationToken ct);
}

/// <summary>Outcome of <c>board.criteria.list</c>.</summary>
public abstract record CriteriaListResult
{
    /// <summary>The board's criteria. Cards without a list are absent.</summary>
    public sealed record Listed(IReadOnlyList<CardCriteria> Cards) : CriteriaListResult;

    /// <summary>The request was not valid, or the answer was not understood.</summary>
    public sealed record Invalid(string Reason) : CriteriaListResult;
}

/// <summary>The criteria of one card.</summary>
public sealed record CardCriteria(Guid CardId, IReadOnlyList<CriterionState> Criteria);

/// <summary>One criterion and whether it passes.</summary>
/// <param name="PassedBy">The text the server recorded: <c>system</c> for the verifier, or the reviewer's actor. Null when not passed.</param>
public sealed record CriterionState(
    Guid Id, string Text, IReadOnlyList<string> Steps, string VerifiedBy, bool Passes, string? PassedBy, Guid? CheckRunId, DateTimeOffset? PassedAt);
