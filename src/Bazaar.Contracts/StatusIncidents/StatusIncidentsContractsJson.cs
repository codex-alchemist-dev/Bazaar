using System.Text.Json.Serialization;

namespace Bazaar.Contracts.StatusIncidents;

/// <summary>
/// Source-generated JSON metadata for the status-incidents contracts. Kept apart from <c>WireJsonContext</c>, which only the wire work
/// package edits. Options match that context: camelCase, nulls omitted, unknown members skipped.
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip)]
[JsonSerializable(typeof(StatusOverviewDto))]
[JsonSerializable(typeof(MaintenanceLineDto[]))]
[JsonSerializable(typeof(LintRequestDto))]
[JsonSerializable(typeof(LintReportDto))]
[JsonSerializable(typeof(SaveUpdateDto))]
[JsonSerializable(typeof(DraftIncidentDto))]
[JsonSerializable(typeof(PublishPreviewDto))]
[JsonSerializable(typeof(PublishRequestDto))]
[JsonSerializable(typeof(StatusErrorDto))]
public sealed partial class StatusIncidentsContractsJsonContext : JsonSerializerContext;
