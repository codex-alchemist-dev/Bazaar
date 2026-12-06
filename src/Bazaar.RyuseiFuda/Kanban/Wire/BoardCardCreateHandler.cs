using Bazaar.Contracts.Kanban;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.Server.Wire.Connection;

namespace Bazaar.RyuseiFuda.Kanban.Wire;

/// <summary>
/// <c>board.card.create</c> (doc 12, Owner board commands [PROPOSED]; the "pin" of Pinning): the owner turns one GC message into a Backlog
/// card from a client. It calls <see cref="TaskService.CreateFromMessageAsync(Guid, Guid, Guid, string, TaskActor, CancellationToken)"/>
/// as the owner principal, so the message-in-GC check, the created event and the GC reason line are the same as for every other caller.
/// Only the owner principal may create; any other principal gets <c>not_found</c>. Every outcome is a <see cref="KanbanCardCreateReply"/>;
/// only a malformed payload is a wire error.
/// </summary>
public sealed class BoardCardCreateHandler(TaskService tasks) : IWireRequestHandler
{
    /// <inheritdoc />
    public string Type => WireTypes.BoardCardCreate;

    /// <inheritdoc />
    public async ValueTask<WireReply> HandleAsync(WireRequestContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        KanbanCardCreateRequest request;
        try
        {
            request = context.Payload<KanbanCardCreateRequest>();
        }
        catch (WireFormatException)
        {
            return WireReply.Fail(WireErrorCodes.BadRequest, "The card create request does not fit its schema.");
        }

        var principal = context.Connection.Principal;
        if (!string.Equals(principal.Kind, "owner", StringComparison.Ordinal))
        {
            return WireReply.Fail(WireErrorCodes.NotFound);
        }

        var codec = context.Connection.Codec;
        if (request.ProjectId == Guid.Empty || request.GcId == Guid.Empty || request.MessageId == Guid.Empty)
        {
            return Reply(codec, KanbanCardCreateStatuses.Invalid, null, "A card needs a project id, a GC id and a message id.");
        }

        var title = request.Title?.Trim();
        if (string.IsNullOrEmpty(title))
        {
            return Reply(codec, KanbanCardCreateStatuses.Invalid, null, "A card needs a title.");
        }

        // The actor comes from the connection, never from the payload.
        var actor = new TaskActor(TaskActorKind.Owner, principal.Id);
        var result = await tasks.CreateFromMessageAsync(request.ProjectId, request.GcId, request.MessageId, title, actor, cancellationToken)
            .ConfigureAwait(false);

        return result.Status switch
        {
            CreateFromMessageStatus.Created => Reply(codec, KanbanCardCreateStatuses.Created, result.TaskId, null),
            CreateFromMessageStatus.UnknownMessage => Reply(codec, KanbanCardCreateStatuses.Refused, null, "No such message."),
            CreateFromMessageStatus.OtherGc => Reply(codec, KanbanCardCreateStatuses.Refused, null, "That message is not in this GC."),
            _ => Reply(codec, KanbanCardCreateStatuses.Refused, null, "The card was not created."),
        };
    }

    private static WireReply Reply(IWireCodec codec, string status, Guid? taskId, string? reason) =>
        WireReply.Ok(codec, new KanbanCardCreateReply(status, taskId, reason));
}
