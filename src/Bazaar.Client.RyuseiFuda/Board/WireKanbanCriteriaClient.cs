using Bazaar.Client.Abstractions.Wire;
using Bazaar.Contracts.Kanban;
using Bazaar.Contracts.Wire;

namespace Bazaar.Client.RyuseiFuda.Board;

/// <summary><see cref="IKanbanCriteriaClient"/> over the wire: <c>board.criteria.list</c> (doc 12, Acceptance contract). A schema rejection is an Invalid result; any other wire error is thrown.</summary>
public sealed class WireKanbanCriteriaClient(IWireRequester requests) : IKanbanCriteriaClient
{
    /// <inheritdoc />
    public async Task<CriteriaListResult> ListAsync(Guid projectId, CancellationToken ct)
    {
        KanbanCriteriaListReply reply;
        try
        {
            reply = await requests.RequestAsync<KanbanCriteriaListRequest, KanbanCriteriaListReply>(
                WireTypes.BoardCriteriaList, new KanbanCriteriaListRequest(projectId), ct).ConfigureAwait(false);
        }
        catch (WireRequestException ex) when (ex.Error.Code == WireErrorCodes.BadRequest)
        {
            return new CriteriaListResult.Invalid(ex.Error.Message ?? "The server did not accept the request.");
        }

        return Map(reply);
    }

    /// <summary>Maps a wire reply onto the pane's types.</summary>
    public static CriteriaListResult Map(KanbanCriteriaListReply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);

        return new CriteriaListResult.Listed([.. (reply.Cards ?? []).Select(card => new CardCriteria(card.CardId,
            [.. (card.Criteria ?? []).OrderBy(c => c.Position).Select(c => new CriterionState(
                c.Id, c.Text, c.Steps ?? [], c.VerifiedBy, c.Passes, c.PassedBy, c.CheckRunId, c.PassedAt))]))]);
    }
}
