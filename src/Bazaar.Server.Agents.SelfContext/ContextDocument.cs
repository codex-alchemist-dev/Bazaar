using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bazaar.Contracts.Gateway;

namespace Bazaar.Server.Agents.SelfContext;

/// <summary>
/// The agent-facing JSON form of a working history, and back (doc 06 "Harness profiles" item 4: the gateway's message shape). A message is
/// <c>{role, text, tool_call_id?, tool_calls?: [{id, name, arguments}]}</c>. The provider's opaque call token is never shown; it is put back from
/// the recorded history by call id.
/// </summary>
internal static class ContextDocument
{
    private static readonly string[] _roles = ["system", "user", "assistant", "tool"];

    public static string RoleName(ModelRole role) => _roles[(int)role];

    /// <summary>A short, stable hash of a history: the first 16 hex characters of the SHA-256 of its messages as JSON.</summary>
    public static string Hash(IReadOnlyList<ModelMessage> messages)
    {
        var json = ToArray(messages, withIndex: false).ToJsonString();
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json)))[..16];
    }

    /// <summary>What <c>context.read</c> returns: the hash to pass back, the size, and the numbered messages.</summary>
    public static string Read(IReadOnlyList<ModelMessage> messages, IReadOnlyList<ModelMessage> protectedMessages) =>
        new JsonObject
        {
            ["ok"] = true,
            ["hash"] = Hash(messages),
            ["size"] = Size(messages),
            ["messages"] = ToArray(messages, withIndex: true, protectedMessages),
        }.ToJsonString();

    /// <summary>The size a replacement may not exceed: characters of text, call names and call arguments.</summary>
    public static int Size(IReadOnlyList<ModelMessage> messages)
    {
        var total = 0;
        foreach (var m in messages)
        {
            total += m.Text.Length;
            if (m.ToolCalls is { } calls)
                foreach (var c in calls)
                    total += c.Name.Length + c.ArgumentsJson.Length;
        }

        return total;
    }

    private static JsonArray ToArray(IReadOnlyList<ModelMessage> messages, bool withIndex, IReadOnlyList<ModelMessage>? protectedMessages = null)
    {
        var array = new JsonArray();
        for (var i = 0; i < messages.Count; i++)
        {
            var m = messages[i];
            var node = new JsonObject();
            if (withIndex)
                node["index"] = i;
            node["role"] = RoleName(m.Role);
            node["text"] = m.Text;
            if (m.ToolCallId is not null)
                node["tool_call_id"] = m.ToolCallId;
            if (m.ToolCalls is { Count: > 0 } calls)
            {
                var list = new JsonArray();
                foreach (var c in calls)
                    list.Add(new JsonObject { ["id"] = c.Id, ["name"] = c.Name, ["arguments"] = c.ArgumentsJson });
                node["tool_calls"] = list;
            }

            if (protectedMessages is not null && protectedMessages.Any(p => Same(p, m)))
                node["protected"] = true;
            array.Add(node);
        }

        return array;
    }

    /// <summary>Whether two messages carry the same role, text and call data (the provider token is not compared).</summary>
    public static bool Same(ModelMessage a, ModelMessage b) =>
        a.Role == b.Role && string.Equals(a.Text, b.Text, StringComparison.Ordinal) && a.ToolCallId == b.ToolCallId
        && (a.ToolCalls?.Count ?? 0) == (b.ToolCalls?.Count ?? 0)
        && (a.ToolCalls ?? []).Zip(b.ToolCalls ?? [], (x, y) => x.Id == y.Id && x.Name == y.Name && x.ArgumentsJson == y.ArgumentsJson).All(ok => ok);

    /// <summary>
    /// Builds the replacement an agent asked for from the recorded history: a full <c>messages</c> list, or <c>drop</c> (indexes) and <c>set</c>
    /// ({index, text}) edits. Returns null and a reason when the request cannot be read.
    /// </summary>
    public static (List<ModelMessage>? Messages, string? Error) Build(JsonElement args, IReadOnlyList<ModelMessage> current)
    {
        if (args.TryGetProperty("messages", out var full))
        {
            if (full.ValueKind != JsonValueKind.Array)
                return (null, "messages must be an array.");
            if (args.TryGetProperty("drop", out _) || args.TryGetProperty("set", out _))
                return (null, "Use either messages, or drop and set, not both.");
            var calls = current.SelectMany(m => m.ToolCalls ?? []).ToDictionary(c => c.Id, c => c.ProviderData, StringComparer.Ordinal);
            var list = new List<ModelMessage>();
            foreach (var item in full.EnumerateArray())
            {
                var (message, error) = ParseMessage(item, calls);
                if (message is null)
                    return (null, error);
                list.Add(message);
            }

            return (list, null);
        }

        var result = current.ToList();
        var drop = new HashSet<int>();
        if (args.TryGetProperty("set", out var set))
        {
            if (set.ValueKind != JsonValueKind.Array)
                return (null, "set must be an array of {index, text}.");
            foreach (var edit in set.EnumerateArray())
            {
                if (!edit.TryGetProperty("index", out var i) || !i.TryGetInt32(out var index) || index < 0 || index >= current.Count
                    || !edit.TryGetProperty("text", out var t) || t.ValueKind != JsonValueKind.String)
                    return (null, "Each set entry needs an index inside the history and a text string.");
                result[index] = result[index] with { Text = t.GetString()! };
            }
        }

        if (args.TryGetProperty("drop", out var dropArray))
        {
            if (dropArray.ValueKind != JsonValueKind.Array)
                return (null, "drop must be an array of indexes.");
            foreach (var d in dropArray.EnumerateArray())
            {
                if (!d.TryGetInt32(out var index) || index < 0 || index >= current.Count)
                    return (null, "Every drop index must be inside the history.");
                drop.Add(index);
            }
        }
        else if (!args.TryGetProperty("set", out _))
        {
            return (null, "Pass messages, or drop and/or set.");
        }

        return (result.Where((_, i) => !drop.Contains(i)).ToList(), null);
    }

    private static (ModelMessage? Message, string? Error) ParseMessage(JsonElement item, Dictionary<string, string?> knownCalls)
    {
        if (item.ValueKind != JsonValueKind.Object
            || !item.TryGetProperty("role", out var r) || r.ValueKind != JsonValueKind.String
            || !item.TryGetProperty("text", out var t) || t.ValueKind != JsonValueKind.String)
            return (null, "Every message needs a role and a text string.");
        var role = Array.IndexOf(_roles, r.GetString());
        if (role < 0)
            return (null, "A role must be system, user, assistant or tool.");
        string? callId = item.TryGetProperty("tool_call_id", out var id) && id.ValueKind == JsonValueKind.String ? id.GetString() : null;
        List<ModelToolCall>? calls = null;
        if (item.TryGetProperty("tool_calls", out var tc))
        {
            if (tc.ValueKind != JsonValueKind.Array)
                return (null, "tool_calls must be an array.");
            calls = [];
            foreach (var c in tc.EnumerateArray())
            {
                if (!c.TryGetProperty("id", out var cid) || cid.ValueKind != JsonValueKind.String
                    || !c.TryGetProperty("name", out var cn) || cn.ValueKind != JsonValueKind.String
                    || !c.TryGetProperty("arguments", out var ca) || ca.ValueKind != JsonValueKind.String)
                    return (null, "A tool call needs id, name and arguments (a JSON string).");
                knownCalls.TryGetValue(cid.GetString()!, out var provider);
                calls.Add(new ModelToolCall(cid.GetString()!, cn.GetString()!, ca.GetString()!, provider));
            }
        }

        return (new ModelMessage((ModelRole)role, t.GetString()!, callId, calls), null);
    }
}
