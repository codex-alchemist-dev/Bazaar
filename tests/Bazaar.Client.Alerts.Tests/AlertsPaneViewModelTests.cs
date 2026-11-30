using Bazaar.Contracts.Alerts;
using Bazaar.Contracts.Panes;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Client.Alerts.Tests;

public sealed class AlertsPaneViewModelTests
{
    private static readonly DateTimeOffset _now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    internal static AlertDto Dto(string tier, int rank, string state = "open", string kind = "council.escalation", TimeSpan? age = null, bool canAct = true, Guid? id = null) =>
        new(id ?? Guid.NewGuid(), "council", kind, tier, char.ToUpperInvariant(tier[0]) + tier[1..], rank, "Bazaar.brush.alert." + tier, state, "vote:1",
            new Dictionary<string, string> { ["vote"] = "1" }, "clean", _now - (age ?? TimeSpan.Zero), null, 0, canAct);

    internal sealed class FakeFeed : IAlertFeed
    {
        public AlertFeedSnapshot Snapshot { get; set; } = AlertFeedSnapshot.Of(AlertFeedStatus.Available);

        public AlertActionResult Result { get; set; } = new(AlertActionOutcome.Done);

        public List<string> Calls { get; } = [];

        public DateTimeOffset? SnoozedUntil { get; private set; }

        public ValueTask<AlertFeedSnapshot> ListAsync(CancellationToken cancellationToken)
        {
            Calls.Add("list");
            return ValueTask.FromResult(Snapshot);
        }

        public ValueTask<AlertActionResult> AcknowledgeAsync(Guid alertId, CancellationToken cancellationToken)
        {
            Calls.Add("ack");
            return ValueTask.FromResult(Result);
        }

        public ValueTask<AlertActionResult> SnoozeAsync(Guid alertId, DateTimeOffset until, CancellationToken cancellationToken)
        {
            Calls.Add("snooze");
            SnoozedUntil = until;
            return ValueTask.FromResult(Result);
        }

        public ValueTask<AlertActionResult> ResolveAsync(Guid alertId, CancellationToken cancellationToken)
        {
            Calls.Add("resolve");
            return ValueTask.FromResult(Result);
        }
    }

    private static (AlertsPaneViewModel Pane, FakeFeed Feed) Make(params AlertDto[] alerts)
    {
        var feed = new FakeFeed { Snapshot = new AlertFeedSnapshot(AlertFeedStatus.Available, alerts) };
        return (new AlertsPaneViewModel(feed, new FakeTimeProvider(_now)), feed);
    }

    [Fact]
    public void The_pane_has_its_kind_and_starts_unloaded()
    {
        var (pane, _) = Make();

        Assert.Equal(PaneKinds.Alerts, pane.Kind);
        Assert.Equal(AlertsPaneState.NotLoaded, pane.State);
        Assert.Null(pane.Summary);
    }

    [Fact]
    public async Task Alerts_are_ordered_by_tier_rank_then_oldest_first()
    {
        var oldYellow = Dto("yellow", 2, age: TimeSpan.FromHours(5));
        var newYellow = Dto("yellow", 2, age: TimeSpan.FromHours(1));
        var green = Dto("green", 1, age: TimeSpan.FromHours(9));
        var red = Dto("red", 3, age: TimeSpan.FromMinutes(1));
        var (pane, _) = Make(newYellow, green, oldYellow, red);

        await pane.RefreshAsync(Ct);

        Assert.Equal(AlertsPaneState.Available, pane.State);
        Assert.Equal(new[] { red.Id, oldYellow.Id, newYellow.Id, green.Id }, pane.Items.Select(i => i.Id));
    }

    [Fact]
    public async Task The_summary_counts_open_alerts_only_and_groups_by_tier_highest_first()
    {
        var (pane, _) = Make(Dto("yellow", 2), Dto("yellow", 2), Dto("red", 3), Dto("red", 3, "acknowledged"), Dto("green", 1, "snoozed"));

        await pane.RefreshAsync(Ct);

        Assert.Equal(3, pane.Summary!.Total);
        Assert.Equal("3 open: 1 Red, 2 Yellow", pane.Summary.Line);
        Assert.Equal("Red", pane.Summary.Top!.TierName);
        Assert.Equal("3 open: 1 Red, 2 Yellow", pane.StatusText);
    }

    [Fact]
    public async Task No_open_alert_reads_as_calm()
    {
        var (pane, _) = Make();

        await pane.RefreshAsync(Ct);

        Assert.Equal("No open alerts", pane.StatusText);
        Assert.Null(pane.Summary!.Top);
    }

    [Fact]
    public async Task A_server_without_the_module_gives_no_summary_and_says_so()
    {
        var feed = new FakeFeed { Snapshot = AlertFeedSnapshot.Of(AlertFeedStatus.ModuleAbsent) };
        var pane = new AlertsPaneViewModel(feed);

        await pane.RefreshAsync(Ct);

        Assert.Equal(AlertsPaneState.ModuleAbsent, pane.State);
        Assert.Null(pane.Summary);
        Assert.Empty(pane.Items);
        Assert.Equal("This server has no alerts module.", pane.StatusText);
    }

    [Fact]
    public async Task A_refused_caller_sees_why_and_no_list()
    {
        var feed = new FakeFeed { Snapshot = AlertFeedSnapshot.Of(AlertFeedStatus.Forbidden) };
        var pane = new AlertsPaneViewModel(feed);

        await pane.RefreshAsync(Ct);

        Assert.Equal(AlertsPaneState.Forbidden, pane.State);
        Assert.Null(pane.Summary);
    }

    [Fact]
    public async Task A_failed_refresh_keeps_the_list_on_screen_and_says_so()
    {
        var (pane, feed) = Make(Dto("red", 3));
        await pane.RefreshAsync(Ct);

        feed.Snapshot = AlertFeedSnapshot.Of(AlertFeedStatus.Unreachable);
        await pane.RefreshAsync(Ct);

        Assert.Single(pane.Items);
        Assert.Equal(AlertsPaneState.Available, pane.State);
        Assert.Equal("The server could not be reached.", pane.Note);
    }

    [Fact]
    public async Task A_first_read_that_fails_reads_as_unreachable()
    {
        var feed = new FakeFeed { Snapshot = AlertFeedSnapshot.Of(AlertFeedStatus.Unreachable) };
        var pane = new AlertsPaneViewModel(feed);

        await pane.RefreshAsync(Ct);

        Assert.Equal(AlertsPaneState.Unreachable, pane.State);
        Assert.Equal("Alerts could not be reached. Try again.", pane.StatusText);
    }

    [Fact]
    public async Task Acknowledge_replaces_the_row_with_the_servers_answer_and_changes_the_summary()
    {
        var yellow = Dto("yellow", 2);
        var (pane, feed) = Make(yellow);
        await pane.RefreshAsync(Ct);
        feed.Result = new AlertActionResult(AlertActionOutcome.Done, yellow with { State = "acknowledged" });
        var raised = 0;
        pane.Changed += (_, _) => raised++;

        await pane.AcknowledgeAsync(pane.Items[0], Ct);

        Assert.Equal(AlertItemState.Acknowledged, pane.Items[0].State);
        Assert.False(pane.Items[0].CanAcknowledge);
        Assert.Equal("No open alerts", pane.Summary!.Line);
        Assert.Equal(1, raised);
        Assert.Equal(["list", "ack"], feed.Calls);
    }

    [Fact]
    public async Task Snooze_asks_for_the_chosen_length_from_now_and_defaults_to_the_first_choice()
    {
        var yellow = Dto("yellow", 2);
        var (pane, feed) = Make(yellow);
        await pane.RefreshAsync(Ct);
        feed.Result = new AlertActionResult(AlertActionOutcome.Done, yellow with { State = "snoozed", SnoozedUntil = _now.AddHours(1) });

        await pane.SnoozeAsync(pane.Items[0], cancellationToken: Ct);
        Assert.Equal(_now.AddHours(1), feed.SnoozedUntil);
        Assert.Equal(AlertItemState.Snoozed, pane.Items[0].State);
        Assert.False(pane.Items[0].CanSnooze);

        await pane.SnoozeAsync(pane.Items[0], TimeSpan.FromHours(4), Ct);
        Assert.Equal(_now.AddHours(4), feed.SnoozedUntil);
    }

    [Fact]
    public async Task Resolve_removes_the_row()
    {
        var yellow = Dto("yellow", 2);
        var (pane, feed) = Make(yellow, Dto("red", 3));
        await pane.RefreshAsync(Ct);
        feed.Result = new AlertActionResult(AlertActionOutcome.Done, yellow with { State = "resolved" });

        await pane.ResolveAsync(pane.Items.Single(i => i.TierKey == "yellow"), Ct);

        Assert.Equal("red", Assert.Single(pane.Items).TierKey);
    }

    [Theory]
    [InlineData(AlertActionOutcome.Forbidden, "You may not acknowledge this alert.")]
    [InlineData(AlertActionOutcome.NotFound, "That alert is gone.")]
    [InlineData(AlertActionOutcome.Refused, "The server refused: the alert is already closed.")]
    public async Task A_refusal_is_explained_and_the_list_is_read_again(AlertActionOutcome outcome, string note)
    {
        var yellow = Dto("yellow", 2);
        var (pane, feed) = Make(yellow);
        await pane.RefreshAsync(Ct);
        feed.Result = new AlertActionResult(outcome);
        feed.Calls.Clear();

        await pane.AcknowledgeAsync(pane.Items[0], Ct);

        Assert.Equal(note, pane.Note);
        Assert.Equal(["ack", "list"], feed.Calls);
    }

    [Fact]
    public async Task An_unreachable_server_during_an_action_leaves_the_row_and_says_so()
    {
        var (pane, feed) = Make(Dto("yellow", 2));
        await pane.RefreshAsync(Ct);
        feed.Result = new AlertActionResult(AlertActionOutcome.Unavailable);
        feed.Calls.Clear();

        await pane.ResolveAsync(pane.Items[0], Ct);

        Assert.Single(pane.Items);
        Assert.Equal("The server could not be reached.", pane.Note);
        Assert.Equal(["resolve"], feed.Calls);
    }

    [Fact]
    public async Task The_server_decides_who_may_act_and_the_row_only_hides_the_controls()
    {
        var (pane, _) = Make(Dto("yellow", 2, canAct: false), Dto("red", 3, "acknowledged"));
        await pane.RefreshAsync(Ct);

        var red = pane.Items[0];
        var yellow = pane.Items[1];
        Assert.Equal((false, true, true), (red.CanAcknowledge, red.CanSnooze, red.CanResolve));
        Assert.Equal((false, false, false), (yellow.CanAcknowledge, yellow.CanSnooze, yellow.CanResolve));
    }

    [Fact]
    public async Task An_unknown_state_word_reads_as_open()
    {
        var (pane, _) = Make(Dto("yellow", 2, "mystery"));

        await pane.RefreshAsync(Ct);

        Assert.Equal("Open", pane.Items[0].StateWord);
    }
}
