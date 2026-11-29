using System.Text.Json;

namespace Bazaar.Server.GcReactions;

/// <summary>The payload of a <c>reaction</c> event: <c>{"e":"&lt;emoji&gt;","op":"add"|"remove"}</c>.</summary>
public static class ReactionPayload
{
    /// <summary>The JSON text to store for a reaction.</summary>
    public static string Write(string emoji, bool add) =>
        JsonSerializer.Serialize(new Dictionary<string, string> { ["e"] = emoji, ["op"] = add ? "add" : "remove" }, ReactionPayloadJson.Default.DictionaryStringString);

    /// <summary>Reads a stored payload. False for a shape this build does not know, so a newer writer's rows are skipped, not fatal.</summary>
    public static bool TryParse(string json, out string emoji, out bool add)
    {
        emoji = string.Empty;
        add = false;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("e", out var e) || e.ValueKind != JsonValueKind.String
                || !root.TryGetProperty("op", out var op) || op.ValueKind != JsonValueKind.String)
                return false;
            var opText = op.GetString();
            if (opText is not ("add" or "remove") || e.GetString() is not { Length: > 0 } text)
                return false;
            emoji = text;
            add = opText == "add";
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}

[System.Text.Json.Serialization.JsonSerializable(typeof(Dictionary<string, string>))]
internal sealed partial class ReactionPayloadJson : System.Text.Json.Serialization.JsonSerializerContext
{
}
