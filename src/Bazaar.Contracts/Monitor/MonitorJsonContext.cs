using System.Text.Json.Serialization;

namespace Bazaar.Contracts.Monitor;

/// <summary>Source-generated JSON metadata for the watchdog and sleep-wake wire records. camelCase, nulls omitted, unknown members skipped.</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip)]
[JsonSerializable(typeof(WatchdogStateDto))]
[JsonSerializable(typeof(WatchdogVersionsDto))]
[JsonSerializable(typeof(SleepSnapshotDto))]
[JsonSerializable(typeof(SleepActionRequestDto))]
[JsonSerializable(typeof(SleepActionReplyDto))]
[JsonSerializable(typeof(MonitorErrorDto))]
public sealed partial class MonitorJsonContext : JsonSerializerContext;
