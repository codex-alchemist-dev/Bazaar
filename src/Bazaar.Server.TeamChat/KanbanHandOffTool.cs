using System.Text.Json;
using System.Text.Json.Nodes;
using Bazaar.Contracts.Gateway;
using Bazaar.RyuseiFuda.Kanban;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Tools;
using Bazaar.Server.GcPing;

namespace Bazaar.Server.TeamChat;

/// <summary>
/// The <c>kanban.hand_off</c> agent tool (docs/design/12, "Hand-off between agents" [PROPOSED]). The calling agent gives a card to a teammate and says so,
/// in the card's GC, in one message that pings the teammate and has the card attached. The message is the hand-off; the assignment records the owner it names.
/// </summary>
public sealed class KanbanHandOffTool(TaskService? tasks, TeamChatPoster poster) : IContextualTool
{
    /// <summary>What a model is told about the tool.</summary>
    public static ModelToolDefinition Definition { get; } = new(
        TeamChatTools.HandOff,
        "Gives a card to a teammate and tells them in the card's chat: one message that pings them and attaches the card. " +
        "Say in `message` what is done, what is left and where the work is. The teammate must be in the card's chat.",
        """
        {
          "type": "object",
          "properties": {
            "taskId": { "type": "string", "format": "uuid" },
            "toAgentId": { "type": "string", "format": "uuid", "description": "The teammate who takes the card." },
            "message": { "type": "string", "minLength": 1, "description": "The hand-off note." }
          },
          "required": ["taskId", "toAgentId", "message"],
          "additionalProperties": false
        }
        """);

    /// <inheritdoc />
    public async Task<string> ExecuteAsync(JsonElement args, ToolCallContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (tasks is null)
        {
            return TeamChatJson.Refused("unavailable", "The board is not available on this host.");
        }

        var taskId = TeamChatJson.Guid1(args, "taskId", out var taskOk);
        var to = TeamChatJson.Guid1(args, "toAgentId", out var toOk);
        var message = TeamChatJson.Str(args, "message")?.Trim() ?? "";
        if (!taskOk || !toOk || taskId is null || to is null || message.Length == 0)
        {
            return TeamChatJson.Refused("invalid_arguments", "taskId, toAgentId and message are required.");
        }

        if (to == context.AgentId)
        {
            return TeamChatJson.Refused("invalid_arguments", "You cannot hand a card to yourself; claim it instead.");
        }

        var card = await tasks.GetTaskAsync(taskId.Value, cancellationToken).ConfigureAwait(false);
        if (card is null)
        {
            return TeamChatJson.Refused("unknown_task", "No card has that id.");
        }

        // Check the chat first so a hand-off that cannot be said out loud changes nothing.
        var check = await poster.CheckAsync(context.AgentId, card.OriginGcId, [to.Value], cancellationToken).ConfigureAwait(false);
        if (check.Status != AgentPingStatus.Posted)
        {
            return TeamChatRefs.Json(check);
        }

        var actor = new TaskActor(TaskActorKind.Agent, context.AgentId);
        var assigned = await tasks.AssignAsync(card.Id, to.Value, actor, card.Version, new AssignOptions(Announce: false), cancellationToken).ConfigureAwait(false);
        if (assigned.Status != TransitionStatus.Applied)
        {
            return TeamChatJson.Refused("assign_refused", "The card was not assigned: " + assigned.Outcome + ".");
        }

        var post = await poster.PostAsync(
            context.AgentId, context.TurnId, card.OriginGcId, [to.Value], message, [TeamChatRefs.ForTask(card)], new AgentPostOrigin(context.GcId, null), cancellationToken).ConfigureAwait(false);
        if (post.Status == AgentPingStatus.Posted)
        {
            return new JsonObject { ["ok"] = true, ["status"] = "handed_off", ["gcId"] = card.OriginGcId.ToString("D"), ["seq"] = post.Seq }.ToJsonString();
        }

        // A hand-off nobody can read is not a hand-off (owner ruling 2026-12-12: no hidden wakes): give the card back to its previous owner, silently.
        await tasks.AssignAsync(card.Id, card.OwnerAgentId, TaskActor.SystemActor, assigned.Version ?? card.Version + 1, new AssignOptions(Announce: false), cancellationToken).ConfigureAwait(false);
        return TeamChatJson.Refused("post_refused", "The hand-off message was refused, so the card was not handed over.");
    }
}
