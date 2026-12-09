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
