using System.Text.Json.Serialization;

namespace Bazaar.Contracts.IssueFiler;

/// <summary>Source-generated JSON metadata for the Issue Filer wire records. camelCase, nulls omitted, unknown members skipped.</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip)]
[JsonSerializable(typeof(IssueFilerReplyDto))]
public sealed partial class IssueFilerJsonContext : JsonSerializerContext;
