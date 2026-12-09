using System.Text.Json;
using System.Text.Json.Nodes;
using Bazaar.Contracts.Gateway;
using Bazaar.Contracts.Kanban;
using Bazaar.Server.Agents.Turns.Tools;

namespace Bazaar.RyuseiFuda.Kanban;

/// <summary>
/// The <c>kanban.add_criteria</c> agent tool (doc 12, Acceptance contract [PROPOSED]): a planner agent writes the acceptance list of a task
/// that has not started. It calls <see cref="TaskService.AddAcceptanceCriteriaAsync"/> as the calling agent, so the assignee is refused and a
/// started task is refused. There is deliberately no tool that sets a pass: only the server verifier or a named reviewer does that.
/// </summary>
public sealed class KanbanAddCriteriaTool(TaskService tasks) : IContextualTool
{
    /// <summary>The exact registered name.</summary>
    public const string ToolName = "kanban.add_criteria";

    /// <summary>What a model is told about the tool.</summary>
    public static ModelToolDefinition Definition { get; } = new(
        ToolName,
        "Adds acceptance criteria to a task that is still in Backlog or Ready. Each criterion says what must hold, the steps that show it, " +
        "and who verifies it: gate (the server's verification of the linked pull request) or reviewer (a named reviewer). The list " +
        "cannot be edited afterwards, the task's assignee cannot write it, and you cannot mark a criterion as passed.",
        """
        {
          "type": "object",
          "properties": {
            "taskId": { "type": "string", "format": "uuid", "description": "The task to add criteria to." },
            "criteria": {
              "type": "array", "minItems": 1, "maxItems": 50,
              "items": {
                "type": "object",
                "properties": {
                  "text": { "type": "string", "description": "What must hold." },
                  "steps": { "type": "array", "maxItems": 20, "items": { "type": "string" }, "description": "The steps that show it." },
                  "verifiedBy": { "type": "string", "enum": ["gate", "reviewer"] }
                },
                "required": ["text", "verifiedBy"],
                "additionalProperties": false
              }
            }
          },
          "required": ["taskId", "criteria"],
          "additionalProperties": false
        }
        """);

    private readonly TaskService _tasks = tasks ?? throw new ArgumentNullException(nameof(tasks));

    /// <inheritdoc />
    public async Task<string> ExecuteAsync(JsonElement args, ToolCallContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (args.ValueKind != JsonValueKind.Object)
        {
            return Refusal("Arguments must be a JSON object.");
        }

        if (!args.TryGetProperty("taskId", out var idElement) || idElement.ValueKind != JsonValueKind.String ||
            !Guid.TryParse(idElement.GetString(), out var taskId) || taskId == Guid.Empty)
        {
            return Refusal("taskId must be a GUID string.");
        }

        if (!args.TryGetProperty("criteria", out var list) || list.ValueKind != JsonValueKind.Array)
        {
            return Refusal("criteria must be an array.");
        }

        var input = new List<KanbanCriterionInput>();
        foreach (var item in list.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object ||
                !item.TryGetProperty("text", out var text) || text.ValueKind != JsonValueKind.String ||
                !item.TryGetProperty("verifiedBy", out var by) || by.ValueKind != JsonValueKind.String)
            {
                return Refusal("Each criterion needs text and verifiedBy.");
            }

            var steps = new List<string>();
            if (item.TryGetProperty("steps", out var stepList) && stepList.ValueKind != JsonValueKind.Null)
            {
                if (stepList.ValueKind != JsonValueKind.Array || stepList.EnumerateArray().Any(s => s.ValueKind != JsonValueKind.String))
                {
                    return Refusal("steps must be an array of strings.");
                }

                steps.AddRange(stepList.EnumerateArray().Select(s => s.GetString()!));
            }

            input.Add(new KanbanCriterionInput(text.GetString()!, steps, by.GetString()!));
        }

        if (!AcceptanceInput.TryParse(input, out var specs))
        {
            return Refusal("criteria must hold 1 to 50 items; each needs text up to 1000 characters, at most 20 steps and verifiedBy of gate or reviewer.");
        }

        // The actor is the calling agent, never a value from the model's arguments.
        var result = await _tasks.AddAcceptanceCriteriaAsync(taskId, specs, new TaskActor(TaskActorKind.Agent, context.AgentId), cancellationToken).ConfigureAwait(false);
        var node = new JsonObject { ["ok"] = result.Status == AddCriteriaStatus.Added, ["status"] = StatusText(result.Status) };
        if (result.Status == AddCriteriaStatus.Added)
        {
            node["criterionIds"] = new JsonArray([.. result.CriterionIds.Select(id => (JsonNode?)JsonValue.Create(id.ToString("D")))]);
        }

        return node.ToJsonString();
    }

    private static string StatusText(AddCriteriaStatus status) => status switch
    {
        AddCriteriaStatus.Added => "added",
        AddCriteriaStatus.UnknownTask => "unknown_task",
        AddCriteriaStatus.NotAuthorised => "not_authorised",
        AddCriteriaStatus.WorkStarted => "work_started",
        AddCriteriaStatus.TooMany => "too_many",
        _ => "invalid",
    };

    private static string Refusal(string message) =>
        new JsonObject { ["ok"] = false, ["status"] = "invalid_arguments", ["message"] = message }.ToJsonString();
}
