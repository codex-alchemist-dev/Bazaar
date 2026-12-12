using System.Globalization;

namespace Bazaar.Server.Dashboard.AwaitingYou;

/// <summary>
/// The figures the "Awaiting you" section shows (docs/design/02, Since-last-seen dashboard [PROPOSED]). A null figure means the module
/// behind it is not installed, so the item is left out instead of showing a false zero.
/// </summary>
public sealed record AwaitingYouFigures(long? PendingApprovals, long? AccountRequests, long? CardsInReview, long? WardStays);

/// <summary>Reads <see cref="AwaitingYouFigures"/>. The Postgres provider implements it; tests use fakes.</summary>
public interface IAwaitingYouReader
{
    Task<AwaitingYouFigures> ReadAsync(CancellationToken ct);
}

/// <summary>
/// Section "Awaiting you" (id <see cref="DashboardSectionIds.AwaitingYou"/>). Owner only: for anyone else the section is left out. Counts
/// only, never a title or message body (doc 27 offline rule).
/// </summary>
public sealed class AwaitingYouSource(IAwaitingYouReader? reader = null) : IDashboardSectionSource
{
    public const string Title = "Awaiting you";

    public string SectionId => DashboardSectionIds.AwaitingYou;

    public async Task<DashboardSectionResult?> ReadAsync(DashboardViewer viewer, DateTimeOffset? since, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        if (!viewer.IsOwner || reader is null)
        {
            return null;
        }

        var f = await reader.ReadAsync(ct).ConfigureAwait(false);
        var items = new List<DashboardItem>();
        Add(items, "Approvals pending", f.PendingApprovals);
        Add(items, "Account requests", f.AccountRequests);
        Add(items, "Cards in Review", f.CardsInReview);
        Add(items, "Agents in the Psych Ward", f.WardStays);
        return items.Count == 0 ? null : new DashboardSectionResult(Title, items);
    }

    private static void Add(List<DashboardItem> items, string label, long? value)
    {
        if (value is { } n)
        {
            items.Add(new DashboardItem(label, n.ToString(CultureInfo.InvariantCulture)));
        }
    }
}
