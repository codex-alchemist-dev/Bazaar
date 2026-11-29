using System.Text.Json.Nodes;

namespace Bazaar.RyuseiFuda.Kanban.Data;

/// <summary>Builds the JSON payload text of a task event from flat string fields. A null value is written as JSON null.</summary>
public static class KanbanPayload
{
    public static string Build(params (string Key, string? Value)[] fields)
    {
        var obj = new JsonObject();
        foreach (var (key, value) in fields)
        {
            obj[key] = value is null ? null : JsonValue.Create(value);
        }

        return obj.ToJsonString();
    }
}
