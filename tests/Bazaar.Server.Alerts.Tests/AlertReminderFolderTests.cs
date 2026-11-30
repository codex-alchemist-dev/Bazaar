using Bazaar.Server.Alerts;

namespace Bazaar.Server.Alerts.Tests;

public sealed class AlertReminderFolderTests
{
    private static AlertRecord A(string tier, int minute) => new(Guid.NewGuid(), "p", "k", $"f{minute}", tier, AlertState.Open, "s",
        new Dictionary<string, string>(), AlertSourceTrust.Clean, "owner", null, new DateTimeOffset(2026, 11, 30, 8, minute, 0, TimeSpan.Zero),
        null, null, null, null, null, null, 0, DateTimeOffset.UnixEpoch);

    private static readonly AlertTierRegistry _tiers = AlertTierRegistry.Default;

    [Fact]
    public void One_alert_in_a_gc_is_a_plain_line()
    {
        var lines = AlertReminderFolder.Fold([(A("yellow", 1), "gc-1")], 5, 5, _tiers);
        var l = Assert.Single(lines);
        Assert.False(l.IsSummary);
    }

    [Fact]
    public void Several_alerts_for_one_gc_fold_into_one_summary_with_counts()
    {
        var lines = AlertReminderFolder.Fold([(A("red", 1), "gc-1"), (A("yellow", 2), "gc-1"), (A("yellow", 3), "gc-1")], 5, 5, _tiers);
        var l = Assert.Single(lines);
        Assert.True(l.IsSummary);
        Assert.Equal(3, l.AlertIds.Count);
        Assert.Equal(1, l.CountByTier["red"]);
        Assert.Equal(2, l.CountByTier["yellow"]);
    }

    [Fact]
    public void Different_gcs_get_their_own_lines()
    {
        var lines = AlertReminderFolder.Fold([(A("red", 1), "gc-1"), (A("red", 2), "gc-2")], 5, 5, _tiers);
        Assert.Equal(2, lines.Count);
    }

    [Fact]
    public void Over_budget_becomes_a_summary_that_still_lists_every_alert()
    {
        var due = Enumerable.Range(1, 4).Select(i => (A("yellow", i), "me")).ToList();
        var l = Assert.Single(AlertReminderFolder.Fold(due, 2, 5, _tiers));
        Assert.True(l.IsSummary);
        Assert.Equal(4, l.AlertIds.Count);
    }

    [Fact]
    public void Nothing_due_yields_no_lines() => Assert.Empty(AlertReminderFolder.Fold([], 5, 5, _tiers));
}
