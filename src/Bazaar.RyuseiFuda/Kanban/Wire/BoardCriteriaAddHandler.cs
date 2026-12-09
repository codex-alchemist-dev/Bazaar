using Bazaar.Contracts.Kanban;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.Server.Wire.Connection;

namespace Bazaar.RyuseiFuda.Kanban.Wire;

/// <summary>
/// <c>board.criteria.add</c> (doc 12, Acceptance contract [PROPOSED]): the owner appends acceptance criteria to a card in Backlog or Ready.
/// It calls <see cref="TaskService.AddAcceptanceCriteriaAsync"/> as the owner principal. The owner can add a criterion but never set a
/// pass here: passes come only from the verifier or a named reviewer. Any other principal gets <c>not_found</c>. Every outcome is a
/// <see cref="KanbanCriteriaAddReply"/>; only a malformed payload is a wire error.
/// </summary>
public sealed class BoardCriteriaAddHandler(TaskService tasks) : IWireRequestHandler
{
    /// <inheritdoc />
    public string Type => WireTypes.BoardCriteriaAdd;

    /// <inheritdoc />
    public async ValueTask<WireReply> HandleAsync(WireRequestContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        KanbanCriteriaAddRequest request;
        try
        {
            request = context.Payload<KanbanCriteriaAddRequest>();
        }
        catch (WireFormatException)
        {
            return WireReply.Fail(WireErrorCodes.BadRequest, "The criteria request does not fit its schema.");
        }

        var principal = context.Connection.Principal;
        if (!string.Equals(principal.Kind, "owner", StringComparison.Ordinal))
        {
            return WireReply.Fail(WireErrorCodes.NotFound);
        }

        var codec = context.Connection.Codec;
        if (request.ProjectId == Guid.Empty || request.CardId == Guid.Empty)
        {
            return Reply(codec, KanbanCriteriaStatuses.Invalid, [], "Criteria need a project id and a card id.");
        }

        var card = await tasks.GetTaskAsync(request.CardId, cancellationToken).ConfigureAwait(false);
        if (card is null || card.ProjectId != request.ProjectId)
        {
            return Reply(codec, KanbanCriteriaStatuses.Invalid, [], "No such card in this project.");
        }

        if (!AcceptanceInput.TryParse(request.Criteria, out var specs))
        {
            return Reply(codec, KanbanCriteriaStatuses.Invalid, [], "Each criterion needs text, at most 20 steps, and verifiedBy of gate or reviewer.");
        }

        // The actor comes from the connection, never from the payload.
        var result = await tasks.AddAcceptanceCriteriaAsync(request.CardId, specs, new TaskActor(TaskActorKind.Owner, principal.Id), cancellationToken).ConfigureAwait(false);
        return result.Status switch
        {
            AddCriteriaStatus.Added => Reply(codec, KanbanCriteriaStatuses.Added, result.CriterionIds, null),
            AddCriteriaStatus.WorkStarted => Reply(codec, KanbanCriteriaStatuses.Refused, [], "The card has started. The list is agreed before coding."),
            AddCriteriaStatus.TooMany => Reply(codec, KanbanCriteriaStatuses.Refused, [], "A card may carry at most 50 criteria."),
            AddCriteriaStatus.NotAuthorised => Reply(codec, KanbanCriteriaStatuses.Refused, [], "You may not add criteria to that card."),
            _ => Reply(codec, KanbanCriteriaStatuses.Invalid, [], "The criteria are not valid."),
        };
    }

    private static WireReply Reply(IWireCodec codec, string status, IReadOnlyList<Guid> ids, string? reason) =>
        WireReply.Ok(codec, new KanbanCriteriaAddReply(status, ids, reason));
}
