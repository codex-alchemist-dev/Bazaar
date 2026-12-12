using System.Text.Json;
using System.Text.Json.Nodes;
using Bazaar.Contracts.Gateway;
using Bazaar.RyuseiFuda.Kanban;
using Bazaar.Server.Agents.Turns.Tools;

namespace Bazaar.RyuseiFuda.OwnCards;

/// <summary>
/// The <c>kanban.list_mine</c> agent tool (docs/design/12, "Own open cards" [PROPOSED]): the calling agent's own open cards. The agent is
/// always the caller, never an argument. Read-only.
/// </summary>
public sealed class KanbanListMineTool(IAgentCardReader cards, OwnCardsOptions options) : IContextualTool
{
    /// <summary>The exact registered name.</summary>
    public const string ToolName = "kanban.list_mine";

    /// <summary>What a model is told about the tool.</summary>
    public static ModelToolDefinition Definition { get; } = new(
        ToolName,
        "Lists the task cards you own that are not done: in progress first, then review, ready and backlog, the card idle longest first within a column. " +
        "Use it to find work to pick back up. Optional `state` keeps one column; optional `limit` caps the list.",
        """
        {
          "type": "object",
          "properties": {
            "state": { "type": "string", "enum": ["backlog", "ready", "in_progress", "review"], "description": "Only cards in this column." },
            "limit": { "type": "integer", "minimum": 1, "maximum": 50, "description": "At most this many cards (default 20)." }
          },
          "additionalProperties": false
        }
        """);

    /// <inheritdoc />
    public async Task<string> ExecuteAsync(JsonElement args, ToolCallContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (args.ValueKind is not (JsonValueKind.Object or JsonValueKind.Undefined or JsonValueKind.Null))
        {
            return Refused("Arguments must be a JSON object.");
        }

        var maxLimit = Math.Max(1, options.MaxToolLimit);
        var limit = Math.Clamp(options.DefaultToolLimit, 1, maxLimit);
        TaskState? only = null;
        if (args.ValueKind == JsonValueKind.Object)
        {
            if (args.TryGetProperty("limit", out var l) && l.ValueKind != JsonValueKind.Null)
            {
                if (l.ValueKind != JsonValueKind.Number || !l.TryGetInt32(out var n) || n < 1 || n > maxLimit)
                {
                    return Refused($"limit must be a whole number from 1 to {maxLimit}.");
                }

                limit = n;
            }

            if (args.TryGetProperty("state", out var s) && s.ValueKind != JsonValueKind.Null)
            {
                only = s.ValueKind == JsonValueKind.String ? s.GetString() switch
                {
                    "backlog" => TaskState.Backlog,
                    "ready" => TaskState.Ready,
                    "in_progress" => TaskState.InProgress,
                    "review" => TaskState.Review,
                    _ => null,
                } : null;
                if (only is null)
                {
                    return Refused("state must be backlog, ready, in_progress or review.");
                }
            }
        }

        // With a column filter the cut must apply after the filter, so read the most the port serves, then filter and cut.
        var read = await cards.ListOpenAsync(context.AgentId, only is null ? limit + 1 : maxLimit * 10, cancellationToken).ConfigureAwait(false);
        var rows = only is null ? read : [.. read.Where(c => c.State == only)];
        var shown = rows.Take(limit).ToList();
        var array = new JsonArray();
        foreach (var c in shown)
        {
            array.Add(new JsonObject
            {
                ["taskId"] = c.TaskId.ToString("D"),
                ["title"] = c.Title,
                ["state"] = AgentCardsText.StateName(c.State),
                ["projectId"] = c.ProjectId.ToString("D"),
                ["originGcId"] = c.OriginGcId.ToString("D"),
                ["version"] = c.Version,
                ["updatedAt"] = c.UpdatedAt.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            });
        }

        return new JsonObject { ["ok"] = true, ["cards"] = array, ["truncated"] = rows.Count > shown.Count }.ToJsonString();
    }

    private static string Refused(string message) =>
        new JsonObject { ["ok"] = false, ["status"] = "invalid_arguments", ["message"] = message }.ToJsonString();
}
