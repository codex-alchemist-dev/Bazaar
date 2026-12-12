using System.Text.Json;
using System.Text.Json.Nodes;
using Bazaar.Contracts.Gateway;
using Bazaar.RyuseiFuda.Intake;
using Bazaar.RyuseiFuda.Kanban;
using Bazaar.RyuseiFuda.Roadmap;
using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Tools;
using Bazaar.Server.Gc.Create;
using Bazaar.Server.GcPing;
using Bazaar.Server.Setup.FirstRun;

namespace Bazaar.Server.TeamChat;

/// <summary>
/// The <c>gc.start</c> agent tool (docs/design/93, section 10 [PROPOSED]). The calling agent starts a project GC with named teammates and the owner,
/// then opens it with one visible message that pings each teammate and has the objective and card attached.
/// </summary>
public sealed class GcStartTool(
    IGcEnsurer? gcs,
    IFirstRunOwner? owner,
    IAgentStore? agents,
    IIntakeObjectives? objectives,
    TaskService? tasks,
    TeamChatPoster poster,
    IAgentHandleAssigner? handles,
    StartLedger ledger,
    TeamChatOptions options,
    TimeProvider clock) : IContextualTool
{
    /// <summary>What a model is told about the tool.</summary>
    public static ModelToolDefinition Definition { get; } = new(
        TeamChatTools.Start,
        "Starts a group chat with teammates to plan or split work, like a developer opening a channel. The owner is added and can read it. " +
        "Name the roadmap objective the chat is about in `objective` (the Vault path the objective list shows): that objective is the chat's topic. " +
        "`message` is your opening message; each teammate in `memberAgentIds` is pinged with an @mention in front of it and the objective and card are attached. " +
        "There are limits per agent and per day. Talk in the chat afterwards; do not use hidden channels.",
        """
        {
          "type": "object",
          "properties": {
            "title": { "type": "string", "minLength": 1, "maxLength": 120, "description": "Name of the chat." },
            "message": { "type": "string", "minLength": 1, "description": "Your opening message to the team." },
            "memberAgentIds": { "type": "array", "items": { "type": "string", "format": "uuid" }, "minItems": 1, "description": "Teammates to bring in." },
            "objective": { "type": "string", "description": "Vault path of the roadmap objective this chat is about." },
            "taskId": { "type": "string", "format": "uuid", "description": "A card to attach to the opening message (optional)." }
          },
          "required": ["title", "message", "memberAgentIds"],
          "additionalProperties": false
        }
        """);

    /// <inheritdoc />
    public async Task<string> ExecuteAsync(JsonElement args, ToolCallContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!options.Enabled || options.Mode == TeamChatMode.Off)
        {
            return TeamChatJson.Refused("mode_off", "Agent-started chats are switched off.");
        }

        if (objectives is null)
        {
            return TeamChatJson.Refused("unavailable", "Starting chats is not available on this host.");
        }

        var title = TeamChatJson.Str(args, "title")?.Trim() ?? "";
        var message = TeamChatJson.Str(args, "message")?.Trim() ?? "";
        var members = TeamChatJson.Guids(args, "memberAgentIds", out var membersOk).Distinct().Where(m => m != context.AgentId).ToList();
        var taskId = TeamChatJson.Guid1(args, "taskId", out var taskOk);
        if (title.Length is 0 or > TeamChatOptions.TitleMaxLength || title.Contains('\0', StringComparison.Ordinal) || message.Length == 0
            || !membersOk || !taskOk || members.Count == 0 || members.Count > options.MaxMembers)
        {
            return TeamChatJson.Refused("invalid_arguments", $"title (1 to {TeamChatOptions.TitleMaxLength}), message and 1 to {options.MaxMembers} other agents are required.");
        }

        var objectivePath = TeamChatJson.Str(args, "objective")?.Trim();
        IntakeObjective? objective = null;
        if (string.IsNullOrEmpty(objectivePath))
        {
            if (options.Mode == TeamChatMode.Objective)
            {
                return TeamChatJson.Refused("no_objective", "Name the roadmap objective this chat is about.");
            }
        }
        else
        {
            objective = (await objectives.ListAsync(cancellationToken).ConfigureAwait(false)).FirstOrDefault(x => string.Equals(x.Path, objectivePath, StringComparison.Ordinal));
            if (objective is null)
            {
                return TeamChatJson.Refused("unknown_objective", "No roadmap objective has that path.");
            }

            if (objective.Status is not (RoadmapStatus.Planned or RoadmapStatus.Active))
            {
                return TeamChatJson.Refused("objective_closed", "That objective is done or dropped.");
            }
        }

        if (gcs is null || owner is null || agents is null)
        {
            return TeamChatJson.Refused("unavailable", "Starting chats is not available on this host.");
        }

        foreach (var member in members)
        {
            var record = await agents.GetAsync(member, cancellationToken).ConfigureAwait(false);
            if (record is null)
            {
                return TeamChatJson.Refused("unknown_member", "A named agent does not exist.");
            }

            if (record.State is not (AgentState.Active or AgentState.Resting))
            {
                return TeamChatJson.Refused("member_unavailable", "A named agent is not active.");
            }

            // A member with no handle cannot be pinged, so the opening message could not say whom it is for. Settle that before the GC exists:
            // a GC is append-only, and an empty chat would stay (doc 93 section 10). The assigner keeps an existing handle.
            if (handles is not null && await handles.EnsureAgentHandleAsync(member, record.Name, cancellationToken).ConfigureAwait(false) is null)
            {
                return TeamChatJson.Refused("no_handle", "A named agent has no mention handle, so it cannot be pinged.");
            }
        }

        if (await owner.GetOwnerPrincipalIdAsync(cancellationToken).ConfigureAwait(false) is not { } ownerId)
        {
            return TeamChatJson.Refused("no_owner", "The company has no owner yet, so a chat cannot be made owner-visible.");
        }

        var refs = new List<AgentPostRef>();
        if (objective is not null)
        {
            refs.Add(TeamChatRefs.ForObjective(objective.Path, objective.Title));
        }

        if (taskId is { } id)
        {
            var card = tasks is null ? null : await tasks.GetTaskAsync(id, cancellationToken).ConfigureAwait(false);
            if (card is null)
            {
                return TeamChatJson.Refused("unknown_task", "No card has that id.");
            }

            refs.Add(TeamChatRefs.ForTask(card));
        }

        if (!ledger.TryTake(context.AgentId, options.MaxGcsPerAgentPerDay, options.MaxGcsPerDay))
        {
            return TeamChatJson.Refused("cap_reached", "The limit of chats started today has been reached.");
        }

        var day = clock.GetUtcNow().UtcDateTime.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture);
        var gcId = GcCreationRules.DeterministicGcId($"team-chat:{context.AgentId:D}:{title.ToLowerInvariant()}:{day}");
        var metadata = new Dictionary<string, string> { ["started_by"] = context.AgentId.ToString("D") };
        if (objective is not null)
        {
            metadata["objective"] = objective.Path;
        }

        bool created;
        try
        {
            var everyone = new List<Guid> { context.AgentId };
            everyone.AddRange(members);
            everyone.Add(ownerId);
            created = await gcs.EnsureAsync(new GcCreateRequest(gcId, title, context.AgentId, everyone, GcCreationRules.ProjectTypeKey, metadata), cancellationToken).ConfigureAwait(false);
        }
        catch (GcCreateRefusedException)
        {
            ledger.Release(context.AgentId);
            return TeamChatJson.Refused("refused", "The chat could not be created.");
        }

        if (!created)
        {
            ledger.Release(context.AgentId);

            // The chat exists but its opening message was refused earlier (loop guard): the retry posts it, so no chat stays empty.
            if (!ledger.TakeOpening(gcId))
            {
                return new JsonObject { ["ok"] = true, ["status"] = "duplicate", ["gcId"] = gcId.ToString("D") }.ToJsonString();
            }
        }

        var post = await poster.PostAsync(context.AgentId, context.TurnId, gcId, members, message, refs, new AgentPostOrigin(context.GcId, null), cancellationToken).ConfigureAwait(false);
        if (post.Status != AgentPingStatus.Posted)
        {
            ledger.OpeningPending(gcId);
            return TeamChatRefs.Json(post);
        }

        return new JsonObject { ["ok"] = true, ["status"] = "started", ["gcId"] = gcId.ToString("D"), ["seq"] = post.Seq }.ToJsonString();
    }
}
