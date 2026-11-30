using System.Text.Json;
using System.Text.Json.Nodes;
using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Abstractions.Wire;
using Bazaar.Contracts.Kanban;
using Bazaar.Contracts.Panes;
using Bazaar.Contracts.Wire;

namespace Bazaar.Client.RyuseiFuda.Feeds;

/// <summary>
/// The Kanban pane's model from the server's board snapshot (<c>board.snapshot</c>, doc 12). The snapshot is turned into the
/// model shape <see cref="Panes.KanbanPaneViewModel"/> reads: <c>{ "projectId", "cards": [ { "id", "title", "state",
/// "ownerAgentId", "unfinishedBlockerIds", "blockerTitles" } ] }</c>.
/// </summary>
public sealed class KanbanBoardPaneFeed(Guid projectId, IWireSession session) : IPaneModelFeed
{
    /// <inheritdoc />
    public string Kind => PaneKinds.Kanban;

    /// <inheritdoc />
    public Task<JsonElement> LoadModelAsync(CancellationToken cancellationToken) =>
        session.RunAsync(async (requests, token) =>
        {
            var snapshot = await requests.RequestAsync<KanbanBoardRequest, KanbanBoardSnapshot>(
                WireTypes.BoardSnapshot, new KanbanBoardRequest(projectId), token).ConfigureAwait(false);
            return ToModel(snapshot);
        }, cancellationToken);

    /// <summary>The pane model of a board snapshot. Each card keeps the fields the view model reads, and nothing else.</summary>
    internal static JsonElement ToModel(KanbanBoardSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var cards = new JsonArray();
        foreach (var card in snapshot.Cards)
        {
            cards.Add(new JsonObject
            {
                ["id"] = card.Id.ToString(),
                ["title"] = card.Title,
                ["state"] = card.State,
                ["ownerAgentId"] = card.OwnerAgentId?.ToString(),
                ["unfinishedBlockerIds"] = new JsonArray(card.UnfinishedBlockerIds.Select(id => (JsonNode)JsonValue.Create(id.ToString())!).ToArray()),
                ["blockerTitles"] = new JsonArray(card.BlockerTitles.Select(title => (JsonNode)JsonValue.Create(title)!).ToArray()),
            });
        }

        var model = new JsonObject
        {
            ["projectId"] = snapshot.ProjectId.ToString(),
            ["cards"] = cards,
        };
        using var document = JsonDocument.Parse(model.ToJsonString());
        return document.RootElement.Clone();
    }
}
