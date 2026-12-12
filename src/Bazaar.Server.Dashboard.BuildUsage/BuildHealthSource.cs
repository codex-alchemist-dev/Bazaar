using System.Globalization;
using Bazaar.Server.Health;

namespace Bazaar.Server.Dashboard.BuildUsage;

/// <summary>
/// Section "Build health" (id <see cref="DashboardSectionIds.BuildHealthUsage"/>), for any signed-in caller. Aggregates the project health
/// reports (docs/design/25): projects tracked, projects with alerts, builds in the window and the pass rate. A project with no recorded
/// build is a gap and never a pass, so with no builds the pass rate reads "no builds recorded".
/// </summary>
public sealed class BuildHealthSource(
    IHealthReportStore? reports = null,
    IProjectHealthService? health = null,
    IEnumerable<IHealthProjectSource>? projectSources = null) : IDashboardSectionSource
{
    public const string Title = "Build health";

    public string SectionId => DashboardSectionIds.BuildHealthUsage;

    public async Task<DashboardSectionResult?> ReadAsync(DashboardViewer viewer, DateTimeOffset? since, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        if (reports is null || health is null)
        {
            return null;
        }

        // Every project any source knows (pushed reports, boards, Council, loop guard), by its one id; a project with no build is a gap.
        var known = new SortedSet<string>(await reports.ListProjectsAsync(ct).ConfigureAwait(false), StringComparer.Ordinal);
        foreach (var source in projectSources ?? [])
        {
            foreach (var id in await source.ListProjectsAsync(ct).ConfigureAwait(false))
                known.Add(id);
        }

        var projects = known.ToList();
        var withAlerts = 0;
        var runs = 0;
        var passed = 0;
        foreach (var project in projects)
        {
            var report = await health.GetAsync(project, ct).ConfigureAwait(false);
            if (report.Alerts.Count > 0)
            {
                withAlerts++;
            }

            runs += report.Build.Runs;
            passed += report.Build.Passed;
        }

        var rate = runs == 0
            ? "no builds recorded"
            : (100.0 * passed / runs).ToString("0", CultureInfo.InvariantCulture) + "%";
        return new DashboardSectionResult(Title,
        [
            new DashboardItem("Projects tracked", projects.Count.ToString(CultureInfo.InvariantCulture)),
            new DashboardItem("Projects with alerts", withAlerts.ToString(CultureInfo.InvariantCulture)),
            new DashboardItem("Builds in window", runs.ToString(CultureInfo.InvariantCulture)),
            new DashboardItem("Build pass rate", rate),
        ]);
    }
}
