using System.Text.Json.Serialization;

namespace Bazaar.Contracts.HardwareProbe;

/// <summary>
/// Source-generated JSON metadata for the hardware probe wire records (doc 74 section 4). Names are snake_case. Unknown members are
/// skipped on read, so a newer server can add fields without breaking an older client.
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip)]
[JsonSerializable(typeof(HardwareProfileDto))]
[JsonSerializable(typeof(HardwareFactDto))]
[JsonSerializable(typeof(TierReport))]
[JsonSerializable(typeof(AxisTierDto))]
[JsonSerializable(typeof(HardwareProbeErrorDto))]
public sealed partial class HardwareProbeJsonContext : JsonSerializerContext;
