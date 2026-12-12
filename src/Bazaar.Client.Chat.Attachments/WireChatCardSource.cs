using Bazaar.Client.Abstractions.Wire;
using Bazaar.Contracts.Kanban;
using Bazaar.Contracts.Wire;

namespace Bazaar.Client.Chat.Attachments;

/// <summary>The project's cards from <c>board.snapshot</c> (doc 12), for the card picker.</summary>
public sealed class WireChatCardSource(IWireRequester requests, Guid projectId) : IChatCardSource
{
    private readonly IWireRequester _requests = requests ?? throw new ArgumentNullException(nameof(requests));

    /// <inheritdoc />
    public async Task<IReadOnlyList<CardChoice>> ListAsync(CancellationToken cancellationToken)
    {
        var snapshot = await _requests.RequestAsync<KanbanBoardRequest, KanbanBoardSnapshot>(
            WireTypes.BoardSnapshot, new KanbanBoardRequest(projectId), cancellationToken).ConfigureAwait(false);
        return [.. (snapshot.Cards ?? []).Select(c => new CardChoice(c.Id, c.Title, c.State))];
    }
}
