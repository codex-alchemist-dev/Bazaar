using Bazaar.Client.Abstractions.Wire;
using Bazaar.Contracts.Kanban;
using Bazaar.Contracts.Wire;

namespace Bazaar.Client.RyuseiFuda.Board;

/// <summary>
/// <see cref="IKanbanBoardCommandClient"/> over the wire (doc 12, Owner board commands): <c>board.create</c>,
/// <c>board.card.create</c> and <c>board.edge</c>. A schema rejection (<c>bad_request</c>) is an Invalid result; a lost
/// connection or any other wire error is thrown, so the pane keeps the board as it was.
/// </summary>
public sealed class WireKanbanBoardCommandClient(IWireRequester requests) : IKanbanBoardCommandClient
{
    private const string _notUnderstood = "The server's answer was not understood.";

    /// <inheritdoc />
    public async Task<CreateBoardResult> CreateBoardAsync(string name, Guid? projectId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(name);

        KanbanBoardCreateReply reply;
        try
        {
            reply = await requests.RequestAsync<KanbanBoardCreateRequest, KanbanBoardCreateReply>(
                WireTypes.BoardCreate, new KanbanBoardCreateRequest(projectId ?? Guid.Empty, name), ct).ConfigureAwait(false);
        }
        catch (WireRequestException ex) when (ex.Error.Code == WireErrorCodes.BadRequest)
        {
            return new CreateBoardResult.Invalid(ex.Error.Message ?? "The server did not accept the board.");
        }

        return reply.Status switch
        {
            KanbanBoardCreateStatuses.Applied when reply.ProjectId is { } id => new CreateBoardResult.Applied(id),
            KanbanBoardCreateStatuses.Invalid => new CreateBoardResult.Invalid(reply.Reason ?? "The server did not accept the board."),
            _ => new CreateBoardResult.Invalid(_notUnderstood),
        };
    }

    /// <inheritdoc />
    public async Task<PinCardResult> PinCardAsync(Guid projectId, Guid gcId, Guid messageId, string title, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(title);

        KanbanCardCreateReply reply;
        try
        {
            reply = await requests.RequestAsync<KanbanCardCreateRequest, KanbanCardCreateReply>(
                WireTypes.BoardCardCreate, new KanbanCardCreateRequest(projectId, gcId, messageId, title), ct).ConfigureAwait(false);
        }
        catch (WireRequestException ex) when (ex.Error.Code == WireErrorCodes.BadRequest)
        {
            return new PinCardResult.Invalid(ex.Error.Message ?? "The server did not accept the pin.");
        }

        return reply.Status switch
        {
            KanbanCardCreateStatuses.Created when reply.TaskId is { } id => new PinCardResult.Created(id),
            KanbanCardCreateStatuses.Refused => new PinCardResult.Refused(reply.Reason ?? "The server refused the pin."),
            KanbanCardCreateStatuses.Invalid => new PinCardResult.Invalid(reply.Reason ?? "The server did not accept the pin."),
            _ => new PinCardResult.Invalid(_notUnderstood),
        };
    }

    /// <inheritdoc />
    public Task<EdgeResult> AddEdgeAsync(Guid projectId, Guid blockerId, Guid blockedId, CancellationToken ct) =>
        EdgeAsync(projectId, blockerId, blockedId, remove: false, ct);

    /// <inheritdoc />
    public Task<EdgeResult> RemoveEdgeAsync(Guid projectId, Guid blockerId, Guid blockedId, CancellationToken ct) =>
        EdgeAsync(projectId, blockerId, blockedId, remove: true, ct);

    private async Task<EdgeResult> EdgeAsync(Guid projectId, Guid blockerId, Guid blockedId, bool remove, CancellationToken ct)
    {
        KanbanEdgeReply reply;
        try
        {
            reply = await requests.RequestAsync<KanbanEdgeRequest, KanbanEdgeReply>(
                WireTypes.BoardEdge, new KanbanEdgeRequest(projectId, blockerId, blockedId, remove), ct).ConfigureAwait(false);
        }
        catch (WireRequestException ex) when (ex.Error.Code == WireErrorCodes.BadRequest)
        {
            return new EdgeResult.Invalid(ex.Error.Message ?? "The server did not accept the edge.");
        }

        return Map(reply);
    }

    /// <summary>Maps a wire reply onto the pane's result. An unknown status is invalid.</summary>
    internal static EdgeResult Map(KanbanEdgeReply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);

        return reply.Status switch
        {
            KanbanEdgeStatuses.Added => new EdgeResult.Added(),
            KanbanEdgeStatuses.Removed => new EdgeResult.Removed(),
            KanbanEdgeStatuses.NotPresent => new EdgeResult.NotPresent(),
            KanbanEdgeStatuses.NotFound => new EdgeResult.NotFound(),
            KanbanEdgeStatuses.CrossProject => new EdgeResult.CrossProject(),
            KanbanEdgeStatuses.SelfEdge => new EdgeResult.SelfEdge(),
            KanbanEdgeStatuses.Duplicate => new EdgeResult.Duplicate(),
            KanbanEdgeStatuses.Cycle => new EdgeResult.Cycle(reply.CyclePath ?? []),
            KanbanEdgeStatuses.TooManyBlockers => new EdgeResult.TooManyBlockers(),
            KanbanEdgeStatuses.Invalid => new EdgeResult.Invalid(reply.Reason ?? "The server did not accept the edge."),
            _ => new EdgeResult.Invalid(_notUnderstood),
        };
    }
}
