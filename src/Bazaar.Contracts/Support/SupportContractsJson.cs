using System.Text.Json.Serialization;

namespace Bazaar.Contracts.Support;

/// <summary>
/// Source-generated JSON metadata for the support contracts. Kept apart from <c>WireJsonContext</c>, which only the wire work package
/// edits. Options match that context: camelCase, nulls omitted, unknown members skipped.
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip)]
[JsonSerializable(typeof(SupportAccessDto))]
[JsonSerializable(typeof(TicketSummaryDto))]
[JsonSerializable(typeof(TicketSummaryDto[]))]
[JsonSerializable(typeof(TicketThreadDto))]
[JsonSerializable(typeof(TicketMessageDto))]
[JsonSerializable(typeof(TicketLinkChipDto[]))]
[JsonSerializable(typeof(NewTicketDto))]
[JsonSerializable(typeof(PostMessageDto))]
[JsonSerializable(typeof(ChangeStatusDto))]
[JsonSerializable(typeof(AssignDto))]
[JsonSerializable(typeof(KnownIncidentDto[]))]
[JsonSerializable(typeof(SupportErrorDto))]
public sealed partial class SupportContractsJsonContext : JsonSerializerContext;
