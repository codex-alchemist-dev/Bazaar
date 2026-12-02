using Bazaar.Contracts.Kanban;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.Server.Wire.Connection;

namespace Bazaar.RyuseiFuda.Kanban.Wire;

/// <summary>
/// <c>board.create</c> (doc 12, Owner board commands [PROPOSED]): the owner creates a board or renames one from a client. The write is an
/// idempotent upsert of the board's name row, so sending the same request twice changes nothing the second time. An empty project id asks
/// the server to generate one; the reply carries the id either way. Only the owner principal may create; any other principal gets
/// <c>not_found</c>, as <c>board.move</c> does. Every outcome is a <see cref="KanbanBoardCreateReply"/>; only a malformed payload is a wire error.
/// </summary>
public sealed class BoardCreateHandler(IBoardDirectoryWriter boards) : IWireRequestHandler
{
    /// <summary>The longest board name, in characters, after trimming.</summary>
    public const int MaxNameLength = 120;

    /// <inheritdoc />
    public string Type => WireTypes.BoardCreate;

    /// <inheritdoc />
    public async ValueTask<WireReply> HandleAsync(WireRequestContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        KanbanBoardCreateRequest request;
        try
        {
            request = context.Payload<KanbanBoardCreateRequest>();
        }
        catch (WireFormatException)
        {
            return WireReply.Fail(WireErrorCodes.BadRequest, "The board create request does not fit its schema.");
        }

        if (!string.Equals(context.Connection.Principal.Kind, "owner", StringComparison.Ordinal))
        {
            return WireReply.Fail(WireErrorCodes.NotFound);
        }

        var codec = context.Connection.Codec;
        var name = request.Name?.Trim();
        if (string.IsNullOrEmpty(name))
        {
            return WireReply.Ok(codec, new KanbanBoardCreateReply(KanbanBoardCreateStatuses.Invalid, null, "A board needs a name."));
        }

        if (name.Length > MaxNameLength)
        {
            return WireReply.Ok(codec, new KanbanBoardCreateReply(KanbanBoardCreateStatuses.Invalid, null,
                $"A board name is at most {MaxNameLength} characters."));
        }

        var projectId = request.ProjectId == Guid.Empty ? Guid.CreateVersion7() : request.ProjectId;
        await boards.UpsertBoardAsync(projectId, name, cancellationToken).ConfigureAwait(false);
        return WireReply.Ok(codec, new KanbanBoardCreateReply(KanbanBoardCreateStatuses.Applied, projectId));
    }
}
