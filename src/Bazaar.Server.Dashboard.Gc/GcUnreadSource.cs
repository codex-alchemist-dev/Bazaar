using System.Globalization;
using Bazaar.Contracts.Gc;
using Bazaar.Server.Gc.Read;

namespace Bazaar.Server.Dashboard.Gc;

/// <summary>
/// Section "Unread and mentions" (id <see cref="DashboardSectionIds.UnreadMentions"/>) from the GC catch-up read (docs/design/01,
/// "What happened while I was away"): unread GCs, unread messages and unread mentions, as counts only. The GC read position is
/// authoritative, so the client's <c>since</c> is not used.
/// </summary>
public sealed class GcUnreadSource(IGcCatchUpProvider? catchUp = null) : IDashboardSectionSource
{
    public const string Title = "Unread and mentions";

    public string SectionId => DashboardSectionIds.UnreadMentions;

    public async Task<DashboardSectionResult?> ReadAsync(DashboardViewer viewer, DateTimeOffset? since, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(viewer);

        // Without a GC read provider (the GC module is not installed) the section is left out, not failed.
        if (catchUp is null)
            return null;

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
