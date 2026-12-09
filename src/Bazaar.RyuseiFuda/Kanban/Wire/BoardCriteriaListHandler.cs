using Bazaar.Contracts.Kanban;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.Server.Wire.Connection;

namespace Bazaar.RyuseiFuda.Kanban.Wire;

/// <summary>
/// <c>board.criteria.list</c> (doc 12, Acceptance contract [PROPOSED]): reads every acceptance criterion and pass of one board, so a client
/// can show which criteria are met and by whom. Read-only. Owner principal only, as <c>board.snapshot</c>; any other principal gets
/// <c>not_found</c>. Only cards with at least one criterion appear.
/// </summary>
public sealed class BoardCriteriaListHandler(TaskService tasks) : IWireRequestHandler
{
    /// <inheritdoc />
    public string Type => WireTypes.BoardCriteriaList;

    /// <inheritdoc />
    public async ValueTask<WireReply> HandleAsync(WireRequestContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        KanbanCriteriaListRequest request;
        try
        {
            request = context.Payload<KanbanCriteriaListRequest>();
        }
        catch (WireFormatException)
        {
            return WireReply.Fail(WireErrorCodes.BadRequest, "The criteria list request does not fit its schema.");
        }

        if (!string.Equals(context.Connection.Principal.Kind, "owner", StringComparison.Ordinal))
        {
            return WireReply.Fail(WireErrorCodes.NotFound);
        }

        if (request.ProjectId == Guid.Empty)
        {
            return WireReply.Fail(WireErrorCodes.BadRequest, "A criteria list needs a project id.");
        }

        var criteria = await tasks.GetAcceptanceCriteriaForProjectAsync(request.ProjectId, cancellationToken).ConfigureAwait(false);
        var cards = criteria
            .GroupBy(c => c.TaskId)
            .Select(group => new KanbanCardCriteria(group.Key, [.. group.OrderBy(c => c.Position).Select(c => new KanbanCriterionView(
                c.Id, c.Position, c.Text, c.Steps, c.VerifiedBy == AcceptanceVerifier.Reviewer ? "reviewer" : "gate",
                c.Passes, c.PassedBy, c.CheckRunId, c.PassedAt))]))
            .ToList();
        return WireReply.Ok(context.Connection.Codec, new KanbanCriteriaListReply(request.ProjectId, cards));
    }
}
