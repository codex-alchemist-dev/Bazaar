using System.Globalization;
using Bazaar.Contracts.Gc;
using Bazaar.Server.Gc.Postgres;
using Bazaar.Server.Gc.Read;

namespace Bazaar.Server.Dashboard.Gc;

/// <summary>The GC catch-up read the dashboard needs. The production one wraps <see cref="GcCatchUpReader"/>.</summary>
public interface IGcCatchUpProvider
{
    Task<IReadOnlyList<GcCatchUpItem>> GetAsync(GcPrincipal viewer, CancellationToken ct);
}

/// <summary>Reads catch-up rows from Postgres through the existing <see cref="GcCatchUpReader"/>.</summary>
public sealed class PostgresGcCatchUpProvider(GcCatchUpReader reader) : IGcCatchUpProvider
{
    public Task<IReadOnlyList<GcCatchUpItem>> GetAsync(GcPrincipal viewer, CancellationToken ct) => reader.GetAsync(viewer, ct);
}

/// <summary>
/// Section "Unread and mentions" (id <see cref="DashboardSectionIds.UnreadMentions"/>) from the GC catch-up read (docs/design/01,
/// "What happened while I was away"): unread GCs, unread messages and unread mentions, as counts only. The GC read position is
/// authoritative, so the client's <c>since</c> is not used.
/// </summary>
public sealed class GcUnreadSource(IGcCatchUpProvider catchUp) : IDashboardSectionSource
{
    public const string Title = "Unread and mentions";

    public string SectionId => DashboardSectionIds.UnreadMentions;

    public async Task<DashboardSectionResult?> ReadAsync(DashboardViewer viewer, DateTimeOffset? since, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(viewer);

        var kind = viewer.Kind switch
        {
            "owner" => PrincipalKind.Owner,
            "agent" => PrincipalKind.Agent,
            _ => PrincipalKind.Human,
        };
        var items = await catchUp.GetAsync(new GcPrincipal(viewer.Id, kind, string.Empty), ct).ConfigureAwait(false);
        return new DashboardSectionResult(Title,
        [
            new DashboardItem("Unread GCs", Count(items.Count(i => i.UnreadEvents > 0))),
            new DashboardItem("Unread messages", Count(items.Sum(i => i.UnreadEvents))),
            new DashboardItem("Unread mentions", Count(items.Sum(i => i.UnreadMentions))),
        ]);
    }

    private static string Count(long n) => n.ToString(CultureInfo.InvariantCulture);
}
