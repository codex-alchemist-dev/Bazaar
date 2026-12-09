namespace Bazaar.Server.Compliance;

/// <summary>The result of an export run. Names a result by reference and by count; it carries no personal values.</summary>
/// <param name="Succeeded">True when the export was produced.</param>
/// <param name="ResultRef">An opaque reference to the produced export (for example a bundle id). Null when it failed.</param>
/// <param name="FileCount">How many files the export holds.</param>
/// <param name="RefusalReason">A short reason code when it failed, for example <c>exporter_not_configured</c>.</param>
public sealed record DataSubjectExportResult(bool Succeeded, string? ResultRef, int FileCount, string? RefusalReason)
{
    /// <summary>A produced export.</summary>
    public static DataSubjectExportResult Done(string resultRef, int fileCount) => new(true, resultRef, fileCount, null);

    /// <summary>A refused or failed export.</summary>
    public static DataSubjectExportResult Refused(string reason) => new(false, null, 0, reason);
}

/// <summary>
/// The compliance module's port to the personal-field export (doc 44 section 4.6, doc 33). An adapter over the portability exporter
/// implements it. The shipped default is fail-closed: it refuses every export, so an install without an adapter never pretends to export.
/// </summary>
public interface IDataSubjectExporter
{
    /// <summary>Exports one person's personal fields for the owner. Never returns plaintext in the result itself.</summary>
    Task<DataSubjectExportResult> ExportAsync(Guid personId, string actor, CancellationToken ct = default);
}
