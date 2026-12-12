using Bazaar.Server.Health.Metrics;

namespace Bazaar.Server.Health;

/// <summary>
/// Turns the raw reports pushed for a project and day into health facts (doc 25: coverage, analyzer output, package audit). Coverage
/// and analyzer reports stay per toolchain. Only one package audit is read per day: the first by toolchain and source order, because
/// <see cref="HealthFacts.PackageAudit"/> is a single value. No report for a day means no fact, which is a gap, never a zero.
/// </summary>
public sealed class HealthReportFactSource(IHealthReportStore reports) : IHealthFactSource, IHealthProjectSource
{
    public async Task<HealthFacts> ReadAsync(string projectId, DateOnly day, CancellationToken cancellationToken = default)
    {
        var list = await reports.ListAsync(projectId, day, cancellationToken).ConfigureAwait(false);
        var audit = list.FirstOrDefault(r => r.Kind == HealthReportKinds.PackageAudit);
        return new HealthFacts
        {
            CiRuns = [.. list.Where(r => r.Kind == HealthReportKinds.CiRun).Select(r => CiRun(r)).OfType<CiRunFact>()],
            Coverage = [.. list.Where(r => r.Kind == HealthReportKinds.Coverage).Select(r => new CoverageReportFact(r.Toolchain, r.Content, r.SourceRef))],
            Analyzer = [.. list.Where(r => r.Kind == HealthReportKinds.Analyzer).Select(r => new AnalyzerReportFact(r.Toolchain, r.Content, r.SourceRef))],
            PackageAudit = audit is null ? null : new PackageAuditFact(audit.Content, audit.SourceRef),
        };
    }

    /// <summary>A pushed run, read as a fact. The report carries a day, not a time, so the run completes at noon UTC that day. Unreadable content is a gap.</summary>
    public static CiRunFact? CiRun(HealthReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return TryReadPassed(report.Content, out var passed)
            ? new CiRunFact(report.SourceRef, new DateTimeOffset(report.Day.ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero), passed)
            : null;
    }

    /// <summary>True when <paramref name="content"/> is a JSON object with a boolean <c>passed</c>.</summary>
    public static bool TryReadPassed(string content, out bool passed)
    {
        passed = false;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(content);
            if (doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object
                && doc.RootElement.TryGetProperty("passed", out var p)
                && p.ValueKind is System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False)
            {
                passed = p.GetBoolean();
                return true;
            }
        }
        catch (System.Text.Json.JsonException)
        {
        }

        return false;
    }

    public Task<IReadOnlyList<string>> ListProjectsAsync(CancellationToken cancellationToken = default) =>
        reports.ListProjectsAsync(cancellationToken);
}
