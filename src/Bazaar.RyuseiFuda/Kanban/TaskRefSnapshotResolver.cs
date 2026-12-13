using System.Text.Json.Nodes;
using Bazaar.RyuseiFuda.Kanban.Data;
using Bazaar.Server.Gc.Refs;

namespace Bazaar.RyuseiFuda.Kanban;

/// <summary>
/// Makes the frozen snapshot of a <c>task</c> attachment for a person's <c>gc.send</c> (doc 01 "References in one transaction", PROPOSED):
/// <c>{"title","state"}</c> with a lower-case state, the same shape the agent paths write. The task store has no per-viewer visibility check
/// (the board is owner-gated at its own wire handlers), so any authenticated poster may attach a card that exists.
/// </summary>
public sealed class TaskRefSnapshotResolver(IKanbanTaskStore store) : IEntryRefSnapshotResolver
{
    /// <inheritdoc />
    public string Kind => "task";

    /// <inheritdoc />
    public async ValueTask<string?> ResolveAsync(string id, Guid posterId, string? mediaTypeHint, CancellationToken ct)
    {
        if (!Guid.TryParse(id, out var taskId))
            return null;
        var card = await store.GetTaskAsync(taskId, ct).ConfigureAwait(false);
        return card is null
            ? null
            : new JsonObject { ["title"] = card.Title, ["state"] = card.State.ToString().ToLowerInvariant() }.ToJsonString();
    }
}
