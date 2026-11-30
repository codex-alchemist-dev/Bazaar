using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Abstractions.Wire;
using Bazaar.Contracts.Panes;
using Bazaar.Contracts.Ryusei;
using Bazaar.Contracts.Wire;

namespace Bazaar.Client.RyuseiFuda.Feeds;

/// <summary>
/// The Orrery schedule pane's model from the owner's trigger list (<c>ryusei.trigger.list</c>, doc 38 layer 2). Each chip becomes a
/// trigger row: <c>{ "id", "kind", "state", "nextFire", "targetNames", "purpose" }</c>. The chip does not carry target names, so
/// <c>targetNames</c> is sent empty; the schedule shows no targets rather than guessing them. Only the owner may read the list, and
/// the server answers any other principal with not-found, which the pane reports.
/// </summary>
public sealed class TriggerSchedulePaneFeed(Guid projectId, IWireSession session) : IPaneModelFeed
{
    /// <inheritdoc />
    public string Kind => PaneKinds.RyuseiSchedule;

    /// <inheritdoc />
    public Task<JsonElement> LoadModelAsync(CancellationToken cancellationToken) =>
        session.RunAsync(async (requests, token) =>
        {
            var reply = await requests.RequestAsync<RyuseiTriggerListRequest, RyuseiTriggerListReply>(
                WireTypes.RyuseiList, new RyuseiTriggerListRequest(projectId), token).ConfigureAwait(false);
            return ToModel(reply);
        }, cancellationToken);

    /// <summary>The pane model of a trigger list, in the order the server sent it.</summary>
    internal static JsonElement ToModel(RyuseiTriggerListReply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);
        var triggers = new JsonArray();
        foreach (var chip in reply.Triggers)
        {
            triggers.Add(new JsonObject
            {
                ["id"] = chip.TriggerId.ToString(),
                ["kind"] = chip.Kind,
                ["state"] = chip.State,
                ["nextFire"] = chip.NextFireAt?.ToString("O", CultureInfo.InvariantCulture),
                ["targetNames"] = new JsonArray(),
                ["purpose"] = chip.Purpose,
            });
        }

        var model = new JsonObject { ["triggers"] = triggers };
        using var document = JsonDocument.Parse(model.ToJsonString());
        return document.RootElement.Clone();
    }
}
