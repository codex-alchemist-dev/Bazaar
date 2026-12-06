using Bazaar.Contracts.Kanban;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.Server.Wire.Connection;

namespace Bazaar.RyuseiFuda.Kanban.Wire;

/// <summary>
/// <c>board.edge</c> (doc 12, Owner board commands [PROPOSED]): the owner adds or removes one "blocker blocks blocked" edge from a client.
/// It calls <see cref="TaskService.AddBlockerAsync"/> or <see cref="TaskService.RemoveBlockerAsync"/> as the owner principal, so the
/// cycle check, the cross-project rule, the blocker cap and the events are the same as for every other caller. Both cards must be
/// on <c>ProjectId</c>. Only the owner principal may change edges; any other principal gets <c>not_found</c>. Every outcome is a
/// <see cref="KanbanEdgeReply"/>; only a malformed payload is a wire error.
/// </summary>
public sealed class BoardEdgeHandler(TaskService tasks) : IWireRequestHandler
{
    /// <inheritdoc />
    public string Type => WireTypes.BoardEdge;

    /// <inheritdoc />
    public async ValueTask<WireReply> HandleAsync(WireRequestContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        KanbanEdgeRequest request;
        try
        {
            request = context.Payload<KanbanEdgeRequest>();
        }
        catch (WireFormatException)
        {
            return WireReply.Fail(WireErrorCodes.BadRequest, "The edge request does not fit its schema.");
        }

        var principal = context.Connection.Principal;
        if (!string.Equals(principal.Kind, "owner", StringComparison.Ordinal))
        {
            return WireReply.Fail(WireErrorCodes.NotFound);
        }

        var codec = context.Connection.Codec;
        if (request.ProjectId == Guid.Empty || request.BlockerId == Guid.Empty || request.BlockedId == Guid.Empty)
        {
            return Invalid(codec, "An edge needs a project id and two card ids.");
        }

        var blocked = await tasks.GetTaskAsync(request.BlockedId, cancellationToken).ConfigureAwait(false);
        var blocker = await tasks.GetTaskAsync(request.BlockerId, cancellationToken).ConfigureAwait(false);
        if (blocked is null || blocker is null || blocked.ProjectId != request.ProjectId || blocker.ProjectId != request.ProjectId)
        {
            return Invalid(codec, "No such cards in this project.");
        }

        // The actor comes from the connection, never from the payload.
        var actor = new TaskActor(TaskActorKind.Owner, principal.Id);
        var result = request.Remove
            ? await tasks.RemoveBlockerAsync(request.BlockedId, request.BlockerId, actor, cancellationToken).ConfigureAwait(false)
            : await tasks.AddBlockerAsync(request.BlockedId, request.BlockerId, actor, cancellationToken).ConfigureAwait(false);

        return WireReply.Ok(codec, new KanbanEdgeReply(StatusText(result.Status), result.CyclePath));
    }

    private static WireReply Invalid(IWireCodec codec, string reason) =>
        WireReply.Ok(codec, new KanbanEdgeReply(KanbanEdgeStatuses.Invalid, [], reason));

    private static string StatusText(EdgeStatus status) => status switch
    {
        EdgeStatus.Added => KanbanEdgeStatuses.Added,
        EdgeStatus.Removed => KanbanEdgeStatuses.Removed,
        EdgeStatus.NotPresent => KanbanEdgeStatuses.NotPresent,
        EdgeStatus.NotFound => KanbanEdgeStatuses.NotFound,
        EdgeStatus.CrossProject => KanbanEdgeStatuses.CrossProject,
        EdgeStatus.SelfEdge => KanbanEdgeStatuses.SelfEdge,
        EdgeStatus.Duplicate => KanbanEdgeStatuses.Duplicate,
        EdgeStatus.Cycle => KanbanEdgeStatuses.Cycle,
        EdgeStatus.TooManyBlockers => KanbanEdgeStatuses.TooManyBlockers,
        EdgeStatus.GraphTooLarge => KanbanEdgeStatuses.GraphTooLarge,
        _ => KanbanEdgeStatuses.Invalid,
    };
}
