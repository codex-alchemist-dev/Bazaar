using System.Text.Json;
using System.Text.Json.Serialization;
using Bazaar.Server.Agents.Turns;

namespace Bazaar.Server.Interrupts.Agents;

/// <summary>Source-generated JSON for the run request stored with a suspended turn (the store keeps it opaque).</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(TurnRunRequest))]
internal sealed partial class InterruptTurnRequestJson : JsonSerializerContext
{
    internal static string Write(TurnRunRequest request) => JsonSerializer.Serialize(request, Default.TurnRunRequest);

    internal static TurnRunRequest Read(string json) =>
        JsonSerializer.Deserialize(json, Default.TurnRunRequest) ?? throw new JsonException("A suspended turn's request was empty.");
}
