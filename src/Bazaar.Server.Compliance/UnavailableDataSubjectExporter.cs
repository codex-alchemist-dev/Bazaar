namespace Bazaar.Server.Compliance;

/// <summary>
/// The shipped default <see cref="IDataSubjectExporter"/>: it refuses every export with <see cref="ReasonNotConfigured"/>. An install that has
/// not composed an adapter over the portability exporter never pretends to export (fail closed).
/// </summary>
public sealed class UnavailableDataSubjectExporter : IDataSubjectExporter
{
    /// <summary>The refusal reason code.</summary>
    public const string ReasonNotConfigured = "exporter_not_configured";

    /// <inheritdoc />
    public Task<DataSubjectExportResult> ExportAsync(Guid personId, string actor, CancellationToken ct = default) =>
        Task.FromResult(DataSubjectExportResult.Refused(ReasonNotConfigured));
}

/// <summary>The shipped default <see cref="IProcessorRegistry"/>: an empty list flagged as not configured.</summary>
public sealed class EmptyProcessorRegistry : IProcessorRegistry
{
    /// <inheritdoc />
    public bool IsConfigured => false;

    /// <inheritdoc />
    public IReadOnlyList<ProcessorEntry> Processors { get; } = [];
}
