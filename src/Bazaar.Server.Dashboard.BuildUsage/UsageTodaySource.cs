using System.Globalization;
using Bazaar.Server.Observatory;

namespace Bazaar.Server.Dashboard.BuildUsage;

/// <summary>
/// Section "Usage today" (id <see cref="DashboardSectionIds.BuildHealthUsage"/>), owner only. Calls, tokens, estimated cost and lanes near
/// limit for the UTC day, from the Observatory (docs/design/23). The cost is shown as the Observatory's estimate, partial when some calls
/// are unpriced, and unknown when none is priced. It never shows a spend-cap percentage.
/// </summary>
public sealed class UsageTodaySource(IObservatoryService? observatory = null, TimeProvider? time = null) : IDashboardSectionSource
{
    public const string Title = "Usage today";

    public string SectionId => DashboardSectionIds.BuildHealthUsage;

    public async Task<DashboardSectionResult?> ReadAsync(DashboardViewer viewer, DateTimeOffset? since, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        if (!viewer.IsOwner || observatory is null)
        {
            return null;
        }

        var now = (time ?? TimeProvider.System).GetUtcNow();
        var dayStart = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);
        var usage = await observatory.SummarizeAsync(dayStart, dayStart.AddDays(1), ct).ConfigureAwait(false);
        var lanes = await observatory.LanesAsync(ct).ConfigureAwait(false);
        var total = usage.Total;
        return new DashboardSectionResult(Title,
        [
            new DashboardItem("Calls today", total.Calls.ToString(CultureInfo.InvariantCulture)),
            new DashboardItem("Tokens today", TotalTokens(total).ToString(CultureInfo.InvariantCulture)),
            new DashboardItem("Estimated cost today", Cost(total)),
            new DashboardItem("Lanes near limit", lanes.Count(l => l.NearLimit).ToString(CultureInfo.InvariantCulture)),
        ]);
    }

    private static long TotalTokens(UsageGroup g) =>
        g.Tokens.Input + g.Tokens.Output + g.Tokens.CacheWrite5m + g.Tokens.CacheWrite1h + g.Tokens.CacheRead + g.Tokens.Thinking;

    private static string Cost(UsageGroup g)
    {
        if (g.Calls == 0)
        {
            return "$0.00 est.";
        }

        if (g.UnpricedCalls == g.Calls)
        {
            return "unknown";
        }

        var text = "$" + g.CostUsd.ToString("0.00", CultureInfo.InvariantCulture);
        return g.IsCostKnown ? text + " est." : text + " est. (partial)";
    }
}
