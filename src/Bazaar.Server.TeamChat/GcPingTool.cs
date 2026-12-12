using System.Text.Json;
using System.Text.Json.Nodes;
using Bazaar.Contracts.Gateway;
using Bazaar.RyuseiFuda.Kanban;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Tools;
using Bazaar.Server.GcPing;

namespace Bazaar.Server.TeamChat;

/// <summary>
/// The <c>gc.ping</c> agent tool (docs/design/93, section 10 [PROPOSED]): one visible message in a GC the caller is in, with an @mention for each
/// named teammate and the card, objective or PR attached. It is how an agent asks a teammate for a review.
/// </summary>
public sealed class GcPingTool(TeamChatPoster poster, TaskService? tasks) : IContextualTool
{
    /// <summary>What a model is told about the tool.</summary>
    public static ModelToolDefinition Definition { get; } = new(
        TeamChatTools.Ping,
        "Posts one message in a chat you are in, pinging named teammates with an @mention and attaching a card, objective or pull request, " +
        "for example to ask a teammate to review a card. Leave `gcId` out to use the chat you are replying in. " +
        "Your normal reply to a mention is already a message; use this to say more to a named person.",
        """
        {
          "type": "object",
          "properties": {
            "message": { "type": "string", "minLength": 1, "description": "What you want to say." },
            "toAgentIds": { "type": "array", "items": { "type": "string", "format": "uuid" }, "description": "Teammates to ping (must be in the chat)." },
            "gcId": { "type": "string", "format": "uuid", "description": "The chat. Default: the one you are replying in." },
            "taskId": { "type": "string", "format": "uuid", "description": "A card to attach." },
            "objective": { "type": "string", "description": "A roadmap objective path to attach." },
            "prUrl": { "type": "string", "description": "An https pull request URL to attach." }
          },
          "required": ["message"],
          "additionalProperties": false
        }
        """);

    /// <inheritdoc />
    public async Task<string> ExecuteAsync(JsonElement args, ToolCallContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var message = TeamChatJson.Str(args, "message")?.Trim() ?? "";
        var to = TeamChatJson.Guids(args, "toAgentIds", out var toOk);
        var gcArg = TeamChatJson.Guid1(args, "gcId", out var gcOk);
        var taskId = TeamChatJson.Guid1(args, "taskId", out var taskOk);
        if (message.Length == 0 || !toOk || !gcOk || !taskOk)
        {
            return TeamChatJson.Refused("invalid_arguments", "message is required; ids must be GUID strings.");
        }

        if ((gcArg ?? context.GcId) is not { } gcId)
        {
            return TeamChatJson.Refused("no_gc", "This turn has no chat; name one with gcId.");
        }

        var refs = new List<AgentPostRef>();
        if (taskId is { } id)
        {
            var card = tasks is null ? null : await tasks.GetTaskAsync(id, cancellationToken).ConfigureAwait(false);
            if (card is null)
            {
                return TeamChatJson.Refused("unknown_task", "No card has that id.");
            }

            refs.Add(TeamChatRefs.ForTask(card));
        }

        if (TeamChatJson.Str(args, "objective")?.Trim() is { Length: > 0 } objective)
        {
            refs.Add(TeamChatRefs.ForObjective(objective, null));
        }

        if (TeamChatJson.Str(args, "prUrl") is { } url)
        {
            if (TeamChatRefs.ForPr(url) is not { } pr)
            {
                return TeamChatJson.Refused("invalid_arguments", "prUrl must be an https URL.");
            }

            refs.Add(pr);
        }

        var post = await poster.PostAsync(context.AgentId, context.TurnId, gcId, to, message, refs, new AgentPostOrigin(context.GcId, null), cancellationToken).ConfigureAwait(false);
        return post.Status == AgentPingStatus.Posted
            ? new JsonObject { ["ok"] = true, ["status"] = "posted", ["gcId"] = gcId.ToString("D"), ["seq"] = post.Seq }.ToJsonString()
            : TeamChatRefs.Json(post);
    }
}
