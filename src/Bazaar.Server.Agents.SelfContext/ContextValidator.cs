using Bazaar.Contracts.Gateway;

namespace Bazaar.Server.Agents.SelfContext;

/// <summary>
/// The host's check of an edited working context (doc 06 "Harness profiles" item 4): valid shape, the protected messages (System section, Inbox,
/// permission snapshot) unchanged and in order, the newest message unchanged, and no larger than before. Pure; returns the reason a
/// replacement is refused, or null when it may be used.
/// </summary>
internal static class ContextValidator
{
    public static string? Check(IReadOnlyList<ModelMessage> current, IReadOnlyList<ModelMessage> protectedMessages, IReadOnlyList<ModelMessage> replacement)
    {
        if (replacement.Count == 0)
            return "The history cannot be empty.";

        // Shape: every assistant call is answered by exactly one tool message before anything else, and a tool message answers an open call.
        var open = new HashSet<string>(StringComparer.Ordinal);
        foreach (var m in replacement)
        {
            if (m.Role == ModelRole.Tool)
            {
                if (m.ToolCallId is null || !open.Remove(m.ToolCallId))
                    return $"A tool message answers a call that is not open (tool_call_id '{m.ToolCallId}').";
                continue;
            }

            if (open.Count > 0)
                return "Every tool call must be answered by its tool message straight after the assistant message that made it.";
            if (m.ToolCalls is { Count: > 0 } calls)
            {
                if (m.Role != ModelRole.Assistant)
                    return "Only an assistant message can carry tool calls.";
                foreach (var c in calls)
                    if (!open.Add(c.Id))
                        return $"Tool call id '{c.Id}' is used twice.";
            }
        }

        if (open.Count > 0)
            return "A tool call has no tool message after it.";

        // Protected messages stay, in order.
        var from = 0;
        foreach (var p in protectedMessages)
        {
            var at = IndexFrom(replacement, p, from);
            if (at < 0)
                return "A protected message (System section, Inbox or permission snapshot) was changed, moved or removed.";
            from = at + 1;
        }

        if (!ContextDocument.Same(current[^1], replacement[^1]))
            return "The newest message must stay as it is; the agent has not read the result of the next step yet.";

        if (ContextDocument.Size(replacement) > ContextDocument.Size(current))
            return "The edited history is larger than the one it replaces.";
        return null;
    }

    private static int IndexFrom(IReadOnlyList<ModelMessage> list, ModelMessage target, int start)
    {
        for (var i = start; i < list.Count; i++)
            if (ContextDocument.Same(list[i], target))
                return i;
        return -1;
    }
}
