using System.Text.Json;
using System.Text.Json.Nodes;
using Bazaar.Contracts.Gateway;
using Bazaar.Server.Agents.Turns.Tools;

namespace Bazaar.Server.Agents.SelfContext;

/// <summary>The exact names agents call the working-context tools by (doc 06 "Harness profiles" item 4).</summary>
public static class SelfContextToolNames
{
    public const string Read = "context.read";
    public const string Replace = "context.replace";
}

/// <summary><c>context.read</c>: the turn's working history as numbered messages.</summary>
public sealed class ContextReadTool(SelfContextRegistry registry) : IContextualTool
{
    public static ModelToolDefinition Definition { get; } = new(
        SelfContextToolNames.Read,
        "Shows your working history for this turn: every message you have seen, numbered, with a hash. Messages marked protected cannot be changed.",
        """{ "type": "object", "properties": {}, "additionalProperties": false }""");

    public Task<string> ExecuteAsync(JsonElement args, ToolCallContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        return Task.FromResult(registry.TryGet(context.TurnId, out var turn) ? turn!.Read() : NoContext());
    }

    internal static string NoContext() => new JsonObject { ["ok"] = false, ["error"] = "This turn has no editable working context." }.ToJsonString();
}

/// <summary><c>context.replace</c>: prune or rewrite the working history; the host checks it before the next model call.</summary>
public sealed class ContextReplaceTool(SelfContextRegistry registry) : IContextualTool
{
    public static ModelToolDefinition Definition { get; } = new(
        SelfContextToolNames.Replace,
        "Rewrites your working history to keep it short. Pass the hash from your last context.read plus either drop (indexes to remove), set (index and new text, " +
        "for example a summary in place of a long result), or the full messages list. A tool call and its result must be dropped together. " +
        "Indexes refer to what context.read showed; later messages are kept. System, inbox and permission messages and the newest message must stay, and the history may not grow. Refused edits change nothing.",
        """
        {
          "type": "object",
          "properties": {
            "base_hash": { "type": "string", "description": "The hash from your last context.read." },
            "drop": { "type": "array", "items": { "type": "integer" }, "description": "Message indexes to remove." },
            "set": { "type": "array", "items": { "type": "object", "properties": { "index": { "type": "integer" }, "text": { "type": "string" } }, "required": ["index", "text"] } },
            "messages": { "type": "array", "items": { "type": "object" }, "description": "The whole new history, in the shape context.read shows." }
          },
          "required": ["base_hash"],
          "additionalProperties": false
        }
        """);

    public Task<string> ExecuteAsync(JsonElement args, ToolCallContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (args.ValueKind != JsonValueKind.Object)
            return Task.FromResult(new JsonObject { ["ok"] = false, ["error"] = "Arguments must be a JSON object." }.ToJsonString());
        return Task.FromResult(registry.TryGet(context.TurnId, out var turn) ? turn!.Replace(args) : ContextReadTool.NoContext());
    }
}
