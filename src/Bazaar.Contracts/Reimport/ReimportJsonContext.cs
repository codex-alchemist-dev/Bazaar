using System.Text.Json.Serialization;

namespace Bazaar.Contracts.Reimport;

/// <summary>Source-generated JSON metadata for the re-import wire records. camelCase, nulls omitted, unknown members skipped.</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip)]
[JsonSerializable(typeof(ReimportReplyDto))]
[JsonSerializable(typeof(DecideRequestDto))]
[JsonSerializable(typeof(GroupDecideRequestDto))]
public sealed partial class ReimportJsonContext : JsonSerializerContext;
