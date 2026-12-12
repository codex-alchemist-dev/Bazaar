using System.Text.Json;
using System.Text.Json.Nodes;

namespace Bazaar.Server.TeamChat;

internal static class TeamChatJson
{
    public static string Refused(string status, string message) =>
        new JsonObject { ["ok"] = false, ["status"] = status, ["message"] = message }.ToJsonString();

    public static string? Str(JsonElement args, string name) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

    /// <summary>A list of GUID strings. Null when the property is absent; false in <paramref name="ok"/> when an item is not a GUID.</summary>
    public static List<Guid> Guids(JsonElement args, string name, out bool ok)
    {
        ok = true;
        var list = new List<Guid>();
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var p) || p.ValueKind == JsonValueKind.Null)
        {
            return list;
        }

        if (p.ValueKind != JsonValueKind.Array)
        {
            ok = false;
            return list;
        }

        foreach (var item in p.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || !Guid.TryParse(item.GetString(), out var g) || g == Guid.Empty)
            {
                ok = false;
                return list;
            }

            list.Add(g);
        }

        return list;
    }

    public static Guid? Guid1(JsonElement args, string name, out bool ok)
    {
        ok = true;
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var p) || p.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (p.ValueKind != JsonValueKind.String || !Guid.TryParse(p.GetString(), out var g) || g == Guid.Empty)
        {
            ok = false;
            return null;
        }

        return g;
    }
}
