using Bazaar.Contracts.Wire;

namespace Bazaar.Contracts.Kanban;

/// <summary>One acceptance criterion to add (doc 12, Acceptance contract and verifier-only pass flags).</summary>
/// <param name="Text">What must hold. Not blank, at most 1000 characters.</param>
/// <param name="Steps">The steps that show it, at most 20, each at most 1000 characters. May be empty.</param>
/// <param name="VerifiedBy">Who normally verifies it: <c>gate</c> (the server verification gate) or <c>reviewer</c> (a named reviewer).</param>
public sealed record KanbanCriterionInput(string Text, IReadOnlyList<string> Steps, string VerifiedBy);

/// <summary>Payload of the <c>board.criteria.add</c> request: append acceptance criteria to one card that has not started (doc 12, Acceptance contract).</summary>
/// <param name="ProjectId">Board the card belongs to.</param>
/// <param name="CardId">Task id of the card.</param>
/// <param name="Criteria">The criteria to append, in order.</param>
[WirePayload(WireTypes.BoardCriteriaAdd)]
public sealed record KanbanCriteriaAddRequest(Guid ProjectId, Guid CardId, IReadOnlyList<KanbanCriterionInput> Criteria);

/// <summary>The wire spelling of <see cref="KanbanCriteriaAddReply.Status"/>.</summary>
public static class KanbanCriteriaStatuses
{
    /// <summary>The criteria were added; <see cref="KanbanCriteriaAddReply.CriterionIds"/> lists them.</summary>
    public const string Added = "added";

    /// <summary>The card is past Ready, or the list would pass the 50-criterion cap. Nothing changed.</summary>
    public const string Refused = "refused";

    /// <summary>The request was not valid (empty id, unknown card, empty list or a criterion outside the limits). Nothing changed.</summary>
    public const string Invalid = "invalid";
}

/// <summary>Reply to <c>board.criteria.add</c>. Every outcome is a reply; only a malformed payload or a denied principal is a wire error.</summary>
/// <param name="Status">One of <see cref="KanbanCriteriaStatuses"/>.</param>
/// <param name="CriterionIds">The new criterion ids when added, otherwise empty.</param>
/// <param name="Reason">Why the request was refused or invalid, in words the owner can read. Null when added.</param>
[WirePayload]
public sealed record KanbanCriteriaAddReply(string Status, IReadOnlyList<Guid> CriterionIds, string? Reason = null);

/// <summary>Payload of the <c>board.criteria.list</c> request: read every acceptance criterion and pass of one board (doc 12, Acceptance contract).</summary>
/// <param name="ProjectId">The board to read.</param>
[WirePayload(WireTypes.BoardCriteriaList)]
public sealed record KanbanCriteriaListRequest(Guid ProjectId);

/// <summary>One criterion with its pass flag, as the board shows it.</summary>
/// <param name="Id">Criterion id.</param>
/// <param name="Position">Order within the card, from 0.</param>
/// <param name="Text">What must hold.</param>
/// <param name="Steps">The steps that show it.</param>
/// <param name="VerifiedBy">Who normally verifies it: <c>gate</c> or <c>reviewer</c>.</param>
/// <param name="Passes">True when the verifier or a named reviewer set the pass.</param>
/// <param name="PassedBy">Who set it: <c>system</c> for the server verifier, or the reviewer's actor text. Null when not passed.</param>
/// <param name="CheckRunId">The check run that backs a verifier pass. Null otherwise.</param>
/// <param name="PassedAt">When the pass was set. Null when not passed.</param>
public sealed record KanbanCriterionView(
    Guid Id,
    int Position,
    string Text,
    IReadOnlyList<string> Steps,
    string VerifiedBy,
    bool Passes,
    string? PassedBy,
    Guid? CheckRunId,
    DateTimeOffset? PassedAt);

/// <summary>The criteria of one card.</summary>
/// <param name="CardId">Task id of the card.</param>
/// <param name="Criteria">Its criteria in order.</param>
public sealed record KanbanCardCriteria(Guid CardId, IReadOnlyList<KanbanCriterionView> Criteria);

/// <summary>Reply to <c>board.criteria.list</c>. Only cards that have at least one criterion appear.</summary>
/// <param name="ProjectId">The board that was read.</param>
/// <param name="Cards">The cards with criteria, oldest first.</param>
[WirePayload]
public sealed record KanbanCriteriaListReply(Guid ProjectId, IReadOnlyList<KanbanCardCriteria> Cards);
