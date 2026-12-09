using System.Globalization;
using Bazaar.Server.Retention;
using Cdax.Settings;

namespace Bazaar.Server.Compliance;

/// <summary>
/// Generates the compliance reports of doc 48 section 12 from the embedded templates and the sources: the data inventory, the retention table,
/// the processor registry, the data-subject request store, the audit chain summary, the incident log and the erasure proofs. A source that is
/// not composed (or that fails) is named in <see cref="ComplianceReport.MissingSources"/> and in its section, never silently left out. Every report
/// carries <see cref="Disclaimer"/>. Reports hold names, counts and ids only.
/// </summary>
public sealed class ComplianceReportGenerator(
    IDataInventory? inventory = null,
    IRetentionPolicy? retention = null,
    IProcessorRegistry? processors = null,
    IAuditSummarySource? auditSummary = null,
    IIncidentLogSource? incidents = null,
    IErasureProofSource? erasureProofs = null,
    IDsrStore? requests = null,
    ISettingStore? settings = null,
    TimeProvider? time = null) : IComplianceReportGenerator
{
    /// <summary>The statement every report carries.</summary>
    public const string Disclaimer = "Generated, not certified. Needs counsel review.";

    private const string _sourceNotComposed = "source not composed";
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <inheritdoc />
    public IReadOnlyList<string> TemplateIds { get; } = [.. ReportTemplates.Embedded.Select(t => t.Id)];

    /// <inheritdoc />
    public async Task<ComplianceReport?> GenerateAsync(string templateId, DateTimeOffset from, DateTimeOffset until, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(templateId);
        if (until <= from)
            throw new ArgumentOutOfRangeException(nameof(until), "The end of the range must be after its start.");
        var template = ReportTemplates.Embedded.FirstOrDefault(t => t.Id == templateId);
        if (template is null)
            return null;

        var dir = settings is null ? null : await settings.GetAsync(ComplianceSettings.ReportOverlayDirectory, cancellationToken: ct).ConfigureAwait(false);
        var merged = ReportTemplates.Merge(template, dir);
        var missing = new List<string>();
        var sections = new List<ReportSection>();
        foreach (var section in merged.Template.Sections)
            sections.Add(await RenderAsync(section, from, until, missing, ct).ConfigureAwait(false));

        return new ComplianceReport(
            template.Id, template.Version, template.Title, template.Scope, from, until, _time.GetUtcNow(), Disclaimer,
            sections, [.. missing.Distinct(StringComparer.Ordinal)], merged.Notes);
    }

    private async Task<ReportSection> RenderAsync(TemplateSection s, DateTimeOffset from, DateTimeOffset until, List<string> missing, CancellationToken ct)
    {
        try
        {
            return s.Source switch
            {
                ReportTemplates.Inventory => Inventory(s, missing),
                ReportTemplates.Retention => Retention(s, missing),
                ReportTemplates.Processors => Processors(s, missing),
                ReportTemplates.DsrHandling => await DsrHandlingAsync(s, from, until, missing, ct).ConfigureAwait(false),
                ReportTemplates.ErasureProofs => await ErasureAsync(s, from, until, missing, ct).ConfigureAwait(false),
                ReportTemplates.AuditChain => await AuditAsync(s, from, until, missing, ct).ConfigureAwait(false),
                ReportTemplates.Incidents => await IncidentsAsync(s, from, until, missing, ct).ConfigureAwait(false),
                ReportTemplates.AccessReviews => Missing(s, "access-reviews", missing, "source not composed (no access review source exists yet)"),
                _ => new ReportSection(s.Id, s.Title, Lines(s.Text), [], [], false),
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A failing source is named, not hidden, and does not take the rest of the report with it.
            return Missing(s, s.Source, missing, "source failed");
        }
    }

    private static ReportSection Missing(TemplateSection s, string sourceId, List<string> missing, string reason = _sourceNotComposed)
    {
        missing.Add(sourceId);
        return new ReportSection(s.Id, s.Title, [.. Lines(s.Text), $"{reason}: {sourceId}"], [], [], true);
    }

    private static List<string> Lines(string text) => text.Length == 0 ? [] : [text];

    private ReportSection Inventory(TemplateSection s, List<string> missing)
    {
        if (inventory is null)
            return Missing(s, AccessReportBuilder.InventorySource, missing);
        var rows = inventory.Entries.Select(e => (IReadOnlyList<string>)
            [e.Category, e.Store, e.Fields.Count == 0 ? "*" : string.Join(", ", e.Fields), e.Purpose, e.ContainsPersonalData ? "yes" : "no"]).ToList();
        return new ReportSection(s.Id, s.Title, Lines(s.Text), ["Category", "Store", "Fields", "Purpose", "Personal data"], rows, false);
    }

    private ReportSection Retention(TemplateSection s, List<string> missing)
    {
        if (inventory is null)
            return Missing(s, AccessReportBuilder.InventorySource, missing);
        if (retention is null)
            return Missing(s, AccessReportBuilder.RetentionSource, missing);
        var rows = inventory.Entries.Select(e => e.Category).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
            .Select(c => (IReadOnlyList<string>)[c, RetentionWords.Describe(retention.Find(c))]).ToList();
        return new ReportSection(s.Id, s.Title, Lines(s.Text), ["Category", "Retention"], rows, false);
    }

    private ReportSection Processors(TemplateSection s, List<string> missing)
    {
        if (processors is not { IsConfigured: true })
            return Missing(s, AccessReportBuilder.ProcessorSource, missing, "not configured");
        var rows = processors.Processors.Select(p => (IReadOnlyList<string>)[p.Name, p.Purpose, string.Join(", ", p.Categories)]).ToList();
        return new ReportSection(s.Id, s.Title, Lines(s.Text), ["Processor", "Purpose", "Categories"], rows, false);
    }

    private async Task<ReportSection> DsrHandlingAsync(TemplateSection s, DateTimeOffset from, DateTimeOffset until, List<string> missing, CancellationToken ct)
    {
        if (requests is null)
            return Missing(s, "dsr-store", missing);
        var list = await requests.ListReceivedAsync(from, until, ct).ConfigureAwait(false);
        var now = _time.GetUtcNow();
        var rows = Enum.GetValues<DsrKind>().Select(k =>
        {
            var ofKind = list.Where(r => r.Kind == k).ToList();
            return (IReadOnlyList<string>)[k.ToString(), Count(ofKind, DsrStatus.Open), Count(ofKind, DsrStatus.InProgress), Count(ofKind, DsrStatus.Completed), Count(ofKind, DsrStatus.Refused)];
        }).ToList();
        var overdue = list.Count(r => r.IsOverdue(now));
        return new ReportSection(
            s.Id, s.Title,
            [.. Lines(s.Text), $"Received in range: {list.Count}", $"Overdue at generation time: {overdue}"],
            ["Kind", "Open", "In progress", "Completed", "Refused"], rows, false);

        static string Count(List<DataSubjectRequest> l, DsrStatus st) => l.Count(r => r.Status == st).ToString(CultureInfo.InvariantCulture);
    }

    private async Task<ReportSection> ErasureAsync(TemplateSection s, DateTimeOffset from, DateTimeOffset until, List<string> missing, CancellationToken ct)
    {
        if (erasureProofs is null)
            return Missing(s, "erasure-proofs", missing);
        var p = await erasureProofs.SummariseAsync(from, until, ct).ConfigureAwait(false);
        return new ReportSection(s.Id, s.Title, [.. Lines(s.Text), $"Proofs issued in range: {p.Proofs}", $"Proofs verified: {p.ProofsVerified}"], [], [], false);
    }

    private async Task<ReportSection> AuditAsync(TemplateSection s, DateTimeOffset from, DateTimeOffset until, List<string> missing, CancellationToken ct)
    {
        if (auditSummary is null)
            return Missing(s, "audit-summary", missing);
        var a = await auditSummary.SummariseAsync(from, until, ct).ConfigureAwait(false);
        var verdict = a.ChainVerified switch { true => "verified", false => "FAILED verification", null => "not checked" };
        var rows = a.CountsByKindFamily.OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => (IReadOnlyList<string>)[kv.Key, kv.Value.ToString(CultureInfo.InvariantCulture)]).ToList();
        return new ReportSection(s.Id, s.Title, [.. Lines(s.Text), $"Entries in range: {a.Records}", $"Chain: {verdict}"], ["Kind family", "Entries"], rows, false);
    }

    private async Task<ReportSection> IncidentsAsync(TemplateSection s, DateTimeOffset from, DateTimeOffset until, List<string> missing, CancellationToken ct)
    {
        if (incidents is null)
            return Missing(s, "incident-log", missing);
        var i = await incidents.SummariseAsync(from, until, ct).ConfigureAwait(false);
        var rows = i.BySeverity.OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => (IReadOnlyList<string>)[kv.Key, kv.Value.ToString(CultureInfo.InvariantCulture)]).ToList();
        return new ReportSection(s.Id, s.Title, [.. Lines(s.Text), $"Incidents opened in range: {i.Total}", $"Still open: {i.Open}"], ["Severity", "Incidents"], rows, false);
    }
}
