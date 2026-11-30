using System.Text.Json.Serialization;

namespace Bazaar.Contracts.Alerts;

/// <summary>
/// Source-generated JSON metadata for the alert contracts. Kept apart from <c>WireJsonContext</c>, which only the wire work package
/// edits. Options match that context: camelCase, nulls omitted, unknown members skipped.
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip)]
[JsonSerializable(typeof(AlertDto))]
[JsonSerializable(typeof(AlertDto[]))]
[JsonSerializable(typeof(AlertSnoozeDto))]
public sealed partial class AlertContractsJsonContext : JsonSerializerContext;
