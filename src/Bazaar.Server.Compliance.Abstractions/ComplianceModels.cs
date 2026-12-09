namespace Bazaar.Server.Compliance;

/// <summary>One data category in an access report: what is held, where, why and for how long. Names only.</summary>
/// <param name="Category">The retention category id.</param>
/// <param name="Stores">The stores that hold it.</param>
/// <param name="Fields">The fields that can hold personal data as <c>store.field</c>; <c>store.*</c> when the inventory names the whole store.</param>
/// <param name="Purposes">Why the data is kept, one line per store.</param>
/// <param name="Retention">The retention rule in words: <c>kept</c> or the period and the removal method.</param>
public sealed record AccessCategory(string Category, IReadOnlyList<string> Stores, IReadOnlyList<string> Fields, IReadOnlyList<string> Purposes, string Retention);

/// <summary>
/// The access report of doc 48 section 12: categories held, purposes, recipients and retention. It lists category, store and field
/// names from the data inventory and holds no personal value.
/// </summary>
/// <param name="GeneratedAt">When it was generated.</param>
/// <param name="Categories">One entry per category that can hold personal data.</param>
/// <param name="Recipients">The listed processors.</param>
/// <param name="RecipientsConfigured">False when no processors were listed: the report says so instead of claiming none.</param>
/// <param name="MissingSources">Sources that were not composed, so a reader sees what the report could not cover.</param>
/// <param name="ScopeNotes">
/// What a person's export does not cover, as plain statements read from data (doc 48 section 12, PROPOSED): columns sealed under agent- or
/// GC-scoped keys are not part of a person's export. Null only for a report built before this field existed.
/// </param>
public sealed record AccessReport(
    DateTimeOffset GeneratedAt,
    IReadOnlyList<AccessCategory> Categories,
    IReadOnlyList<ProcessorEntry> Recipients,
    bool RecipientsConfigured,
    IReadOnlyList<string> MissingSources,
    IReadOnlyList<string>? ScopeNotes = null);

/// <summary>One table or paragraph block of a generated report.</summary>
/// <param name="Id">The section id from the template.</param>
/// <param name="Title">The section title.</param>
/// <param name="Paragraphs">Prose lines.</param>
/// <param name="Columns">Table column names, empty when the section has no table.</param>
/// <param name="Rows">Table rows, each as long as <paramref name="Columns"/>.</param>
/// <param name="SourceMissing">True when the section's source was not composed. The section then says so.</param>
public sealed record ReportSection(
    string Id,
    string Title,
    IReadOnlyList<string> Paragraphs,
    IReadOnlyList<string> Columns,
    IReadOnlyList<IReadOnlyList<string>> Rows,
    bool SourceMissing);

/// <summary>
/// A generated compliance report (doc 48 section 12). Generated, not certified: <see cref="Disclaimer"/> says so and every report carries it.
/// </summary>
/// <param name="TemplateId">The template id, for example <c>gdpr-ropa</c>.</param>
/// <param name="TemplateVersion">The template data version.</param>
/// <param name="Title">The report title.</param>
/// <param name="Scope">What the report covers.</param>
/// <param name="From">Start of the date range (inclusive).</param>
/// <param name="To">End of the date range (exclusive).</param>
/// <param name="GeneratedAt">When it was generated.</param>
/// <param name="Disclaimer">The "generated, not certified" statement.</param>
/// <param name="Sections">The sections, in template order, overlay sections after.</param>
/// <param name="MissingSources">Source ids that were not composed. Never silently omitted.</param>
/// <param name="Overlays">Overlay ids merged in, and overlay files that were skipped with the reason.</param>
public sealed record ComplianceReport(
    string TemplateId,
    int TemplateVersion,
    string Title,
    string Scope,
    DateTimeOffset From,
    DateTimeOffset To,
    DateTimeOffset GeneratedAt,
    string Disclaimer,
    IReadOnlyList<ReportSection> Sections,
    IReadOnlyList<string> MissingSources,
    IReadOnlyList<string> Overlays);

/// <summary>Builds the access report from the data inventory, the retention table and the processor registry.</summary>
public interface IAccessReportBuilder
{
    /// <summary>Builds the report. When the inventory or retention table is not composed, the report is empty and says so in <see cref="AccessReport.MissingSources"/>.</summary>
    AccessReport Build();
}

/// <summary>Generates compliance reports from the embedded templates and the sources.</summary>
public interface IComplianceReportGenerator
{
    /// <summary>The ids of the shipped templates.</summary>
    IReadOnlyList<string> TemplateIds { get; }

    /// <summary>Generates one report. Returns null when <paramref name="templateId"/> is unknown.</summary>
    Task<ComplianceReport?> GenerateAsync(string templateId, DateTimeOffset from, DateTimeOffset until, CancellationToken ct = default);
}
