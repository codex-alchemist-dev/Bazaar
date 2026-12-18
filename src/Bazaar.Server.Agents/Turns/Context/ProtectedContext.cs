using System.Text.Json;
using Bazaar.Contracts.Gateway;
using Bazaar.Server.Agents.Turns;

namespace Bazaar.Server.Agents.Turns.Context;

/// <summary>
/// Which messages of a turn's first context the agent may not change (doc 06 "Harness profiles" item 4): the System section, the Inbox and the
/// permission snapshot. The assembler writes one message per non-empty section in section order, so the manifest says which message is which.
/// A manifest that does not line up with the messages protects every message.
/// </summary>
internal static class ProtectedContext
{
    public static IReadOnlyList<ModelMessage> From(ContextPlan plan)
    {
        try
        {
            using var doc = JsonDocument.Parse(plan.ManifestJson);
            var sections = new List<string>();
            foreach (var section in doc.RootElement.GetProperty("sections").EnumerateArray())
                if (section.GetProperty("items").GetArrayLength() > 0)
                    sections.Add(section.GetProperty("section").GetString() ?? string.Empty);
            if (sections.Count == plan.Messages.Count)
            {
                var result = new List<ModelMessage>();
                for (var i = 0; i < sections.Count; i++)
                    if (sections[i] is nameof(ContextSection.System) or nameof(ContextSection.Inbox) or nameof(ContextSection.PermissionSnapshot))
                        result.Add(plan.Messages[i]);
                return result;
            }
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            // Falls through: protect everything.
        }

        return plan.Messages.ToList();
    }
}
