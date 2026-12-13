using System.Text.Json;
using System.Text.Json.Nodes;
using Bazaar.Contracts.Gateway;
using Bazaar.RyuseiFuda.Kanban;
using Bazaar.RyuseiFuda.Orrery;
using Bazaar.RyuseiFuda.Roadmap;
using Bazaar.Server.Agents.Turns.Tools;

namespace Bazaar.RyuseiFuda.Intake;

/// <summary>
/// The <c>kanban.create_task</c> agent tool (docs/design/12, "Agent task creation (intake)" [PROPOSED]). The calling agent creates a Backlog card
/// under the operator's limits, tied to a roadmap objective; the card is moved to Ready as the system when the objective is active, and
/// an optional assignee is woken through the existing assignment wake. The actor is always the calling agent, never an argument.
/// </summary>
public sealed class KanbanCreateTaskTool(TaskService tasks, IIntakeObjectives objectives, IntakeOptions options, IRyuseiAgentDirectory? directory = null) : IContextualTool
{
    /// <summary>The exact registered name.</summary>
    public const string ToolName = "kanban.create_task";

    /// <summary>What a model is told about the tool.</summary>
    public static ModelToolDefinition Definition { get; } = new(
        ToolName,
        "Creates a task card on the company board in Backlog. Name the roadmap objective it advances in `objective` (the Vault path the objective list shows). " +
        "If the objective is active the card becomes Ready. Give `assigneeAgentId` to hand it to another agent, who is woken to claim it. " +
        "Identical open cards are not duplicated, and there are limits per agent, objective and board.",
        """
        {
          "type": "object",
          "properties": {
            "title": { "type": "string", "minLength": 1, "maxLength": 200, "description": "What the card is about, one line." },
            "objective": { "type": "string", "description": "Vault path of the roadmap objective this card advances." },
            "assigneeAgentId": { "type": "string", "format": "uuid", "description": "Another agent to give the card to (optional)." }
          },
          "required": ["title"],
          "additionalProperties": false
        }
        """);

    private readonly TaskService _tasks = tasks ?? throw new ArgumentNullException(nameof(tasks));
    private readonly IIntakeObjectives _objectives = objectives ?? throw new ArgumentNullException(nameof(objectives));
    private readonly IntakeOptions _options = options ?? throw new ArgumentNullException(nameof(options));
    private readonly IRyuseiAgentDirectory? _directory = directory;

    /// <summary>True when there is no directory to ask, or the directory knows <paramref name="agentId"/> as an active agent.</summary>
    internal static async Task<bool> IsActiveAgentAsync(IRyuseiAgentDirectory? directory, Guid caller, Guid agentId, CancellationToken ct)
    {
        if (directory is null)
        {
            return true;
        }

        var lookup = await directory.ResolveAsync(caller, [agentId], ct).ConfigureAwait(false);
        return lookup.Targets.FirstOrDefault(x => x.AgentId == agentId) is { IsActive: true };
    }

    /// <inheritdoc />
    public async Task<string> ExecuteAsync(JsonElement args, ToolCallContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (_options.Mode == IntakeMode.Off || _options.ProjectId is not { } project)
        {
            return Refused("mode_off", "Agent task creation is switched off.");
        }

        if (args.ValueKind != JsonValueKind.Object)
        {
            return Refused("invalid_arguments", "Arguments must be a JSON object.");
        }

        var title = args.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString()!.Trim() : "";
        if (title.Length is 0 or > IntakeOptions.TitleMaxLength || title.Contains('\0', StringComparison.Ordinal))
        {
            return Refused("invalid_arguments", $"title must be 1 to {IntakeOptions.TitleMaxLength} characters.");
        }

        string? objectivePath = null;
        if (args.TryGetProperty("objective", out var o) && o.ValueKind != JsonValueKind.Null)
        {
            if (o.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(o.GetString()))
            {
                return Refused("invalid_arguments", "objective must be a Vault path.");
            }

            objectivePath = o.GetString()!.Trim();
        }

        Guid? assignee = null;
        if (args.TryGetProperty("assigneeAgentId", out var a) && a.ValueKind != JsonValueKind.Null)
        {
            if (a.ValueKind != JsonValueKind.String || !Guid.TryParse(a.GetString(), out var parsed) || parsed == Guid.Empty)
            {
                return Refused("invalid_arguments", "assigneeAgentId must be a GUID string.");
            }

            assignee = parsed;
        }

        // A real model hands a card to whatever id it has seen in its context, and the only one it always sees is the owner's. A card assigned to a person or to
        // an id nobody holds is never claimed and never revived (found in the real-model loop run, reports/loop-real-model-2026-12-13.md). A small model also
        // ends its turn with prose instead of retrying after a refusal, so the card is still made, unassigned, and the result says why; the dispatch pass then
        // offers it to an idle teammate. Without a directory (no Ryusei project) the check is skipped, as before.
        string? assigneeIgnored = null;
        if (assignee is { } named && !await IsActiveAgentAsync(_directory, context.AgentId, named, cancellationToken).ConfigureAwait(false))
        {
            assignee = null;
            assigneeIgnored = "assigneeAgentId is not an active agent on this team, so the card was made without an assignee. It is offered to an idle teammate; do not retry.";
        }

        // Every card change needs its GC for the reason line, so a turn with no GC cannot create one.
        if (context.GcId is not { } gcId)
        {
            return Refused("no_gc", "This turn has no GC to record the card in.");
        }

        IntakeObjective? objective = null;
        if (objectivePath is null)
        {
            if (_options.Mode == IntakeMode.Objective)
            {
                return Refused("no_objective", "Name the roadmap objective this card advances.");
            }
        }
        else
        {
            objective = (await _objectives.ListAsync(cancellationToken).ConfigureAwait(false)).FirstOrDefault(x => string.Equals(x.Path, objectivePath, StringComparison.Ordinal));
            if (objective is null)
            {
                return Refused("unknown_objective", "No roadmap objective has that path.");
            }

            if (objective.Status is not (RoadmapStatus.Planned or RoadmapStatus.Active))
            {
                return Refused("objective_closed", "That objective is done or dropped.");
            }
        }

        var actor = new TaskActor(TaskActorKind.Agent, context.AgentId);
        var created = await _tasks.CreateAsync(
            new IntakeCreateRequest(project, gcId, title, objectivePath, _options.MaxOpenPerObjective, _options.MaxOpenAgentCardsPerProject),
            actor, cancellationToken).ConfigureAwait(false);
        switch (created.Status)
        {
            case IntakeCreateStatus.Duplicate:
                return new JsonObject { ["ok"] = true, ["status"] = "duplicate", ["taskId"] = created.TaskId!.Value.ToString("D") }.ToJsonString();
            case IntakeCreateStatus.ObjectiveCap:
                return Refused("cap_reached", "That objective already has the most open agent-created cards.");
            case IntakeCreateStatus.ProjectCap:
                return Refused("cap_reached", "The board already has the most open agent-created cards.");
            case IntakeCreateStatus.UnknownGc:
                return Refused("no_gc", "This turn's GC does not exist.");
        }

        var taskId = created.TaskId!.Value;
        var version = created.Version;
        var state = "backlog";
        if (_options.AutoReady && objective?.Status == RoadmapStatus.Active)
        {
            var moved = await _tasks.TransitionAsync(taskId, TaskState.Ready, TaskActor.SystemActor, "objective is active", version, cancellationToken).ConfigureAwait(false);
            if (moved.Status == TransitionStatus.Applied)
            {
                state = "ready";
                version = moved.Version ?? version;
            }
        }

        var node = new JsonObject { ["ok"] = true, ["status"] = "created", ["taskId"] = taskId.ToString("D"), ["state"] = state };
        if (assigneeIgnored is not null)
        {
            node["assigneeIgnored"] = assigneeIgnored;
        }

        if (assignee is { } agent)
        {
            var assigned = await _tasks.AssignAsync(taskId, agent, actor, version, new AssignOptions(Reason: "new card"), cancellationToken).ConfigureAwait(false);
            node["assigned"] = assigned.Status == TransitionStatus.Applied;
            if (assigned.Status != TransitionStatus.Applied)
            {
                node["assignRefusal"] = assigned.Outcome.ToString();
            }
        }

        return node.ToJsonString();
    }

    private static string Refused(string status, string message) =>
        new JsonObject { ["ok"] = false, ["status"] = status, ["message"] = message }.ToJsonString();
}
