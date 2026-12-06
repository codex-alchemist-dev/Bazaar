using System.Text.Json;
using System.Text.Json.Serialization;

namespace Bazaar.Constellation.Http;

/// <summary>
/// The JSON body of <c>POST /constellation/tiles</c>: one viewport request. <c>tier</c> is <c>Far</c>, <c>Mid</c> or <c>Near</c>.
/// The node cap is applied by the server, so a larger <c>max_nodes</c> is clamped, not refused.
/// </summary>
public sealed record ConstellationTileRequestBody(
    [property: JsonPropertyName("view_id")] string? ViewId,
    [property: JsonPropertyName("graph_version")] long GraphVersion,
    [property: JsonPropertyName("tier")] string? Tier,
    [property: JsonPropertyName("min_x")] float MinX,
    [property: JsonPropertyName("min_y")] float MinY,
    [property: JsonPropertyName("min_z")] float MinZ,
    [property: JsonPropertyName("max_x")] float MaxX,
    [property: JsonPropertyName("max_y")] float MaxY,
    [property: JsonPropertyName("max_z")] float MaxZ,
    [property: JsonPropertyName("max_nodes")] int MaxNodes);

/// <summary>One node of the graph read answer: the fields the pane reads (<c>id</c>, <c>label</c>, <c>kind</c>).</summary>
public sealed record ConstellationGraphNodeDto(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("kind")] string Kind);

/// <summary>One edge of the graph read answer: <c>from</c> and <c>to</c> are node ids.</summary>
public sealed record ConstellationGraphEdgeDto(
    [property: JsonPropertyName("from")] string From,
    [property: JsonPropertyName("to")] string To,
    [property: JsonPropertyName("kind")] string Kind);

/// <summary>The JSON answer of <c>POST /constellation/graph</c>, shaped as the Constellation pane's model plus the graph version.</summary>
public sealed record ConstellationGraphResponse(
    [property: JsonPropertyName("graphVersion")] long GraphVersion,
    [property: JsonPropertyName("clustersOnly")] bool ClustersOnly,
    [property: JsonPropertyName("nodeCount")] int NodeCount,
    [property: JsonPropertyName("nodes")] IReadOnlyList<ConstellationGraphNodeDto> Nodes,
    [property: JsonPropertyName("edges")] IReadOnlyList<ConstellationGraphEdgeDto> Edges);

/// <summary>The JSON body of every refusal from the tile route: <c>{"error": code}</c>.</summary>
public sealed record ConstellationTileError([property: JsonPropertyName("error")] string Error);

/// <summary>Source-generated JSON for the tile request and refusal bodies (no reflection at runtime, per the wire rules).</summary>
[JsonSerializable(typeof(ConstellationTileRequestBody))]
[JsonSerializable(typeof(ConstellationTileError))]
[JsonSerializable(typeof(ConstellationGraphResponse))]
[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
public sealed partial class ConstellationTileJsonContext : JsonSerializerContext
{
}
