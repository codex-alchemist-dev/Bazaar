using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Dashboard;

/// <summary>
/// Collects the registered <see cref="IDashboardSectionSource"/>s into the dashboard model. Order: the ids of
/// <see cref="IDashboardOrderReader"/> (setting <c>client.dashboard.order</c>) first, then the sources that list left out in the doc 27
/// default order, then any other source in registration order. A source that returns null or throws leaves its section out, so one
/// failing module never blanks the start screen.
/// </summary>
public sealed partial class DashboardAssembler(
    IEnumerable<IDashboardSectionSource> sources,
    IDashboardOrderReader? order = null,
    ILogger<DashboardAssembler>? logger = null)
{
    private readonly IDashboardSectionSource[] _sources = [.. sources];

    public async Task<IReadOnlyList<DashboardSectionResult>> AssembleAsync(DashboardViewer viewer, DateTimeOffset? since, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(viewer);

        var configured = order is null ? null : await order.GetAsync(ct).ConfigureAwait(false);
        var ranking = new List<string>();
        foreach (var id in (configured ?? []).Concat(DashboardSectionIds.DefaultOrder))
        {
            if (!ranking.Contains(id, StringComparer.Ordinal))
            {
                ranking.Add(id);
            }
        }

        var ordered = _sources
            .Select((s, i) => (Source: s, Index: i, Rank: RankOf(ranking, s.SectionId)))
            .OrderBy(x => x.Rank).ThenBy(x => x.Index)
            .Select(x => x.Source);

        var sections = new List<DashboardSectionResult>();
        foreach (var source in ordered)
        {
            try
            {
                if (await source.ReadAsync(viewer, since, ct).ConfigureAwait(false) is { } section)
                {
                    sections.Add(section);
                }
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                if (logger is not null)
                {
                    LogSectionFailed(logger, e, source.SectionId);
                }
            }
        }

        return sections;
    }

    private static int RankOf(List<string> ranking, string id)
    {
        var rank = ranking.IndexOf(id);
        return rank >= 0 ? rank : int.MaxValue;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Dashboard section {SectionId} failed and was left out")]
    private static partial void LogSectionFailed(ILogger logger, Exception exception, string sectionId);
}
