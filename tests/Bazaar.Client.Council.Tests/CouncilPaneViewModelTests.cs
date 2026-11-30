using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Council.Tests;

/// <summary>The Council pane says it is not connected when no list is supplied, and lists each escalation when one is.</summary>
public class CouncilPaneViewModelTests
{
    private static readonly DateTimeOffset _escalated = new(2026, 11, 20, 9, 0, 0, TimeSpan.Zero);

    private static EscalationCard Card(string subject) => new(
        Guid.NewGuid(),
        Guid.NewGuid(),
        subject,
        "vote",
        "bigger-change",
        ["adopt", "defer"],
        3,
        3,
        false,
        [],
        "tie",
        _escalated,
        _escalated.AddDays(2),
        60,
        null,
        new EscalationTaint(false, 0, 3, []));

    [Fact]
    public void The_pane_is_the_council_kind_with_its_title()
    {
        var pane = new CouncilPaneViewModel(null);

        Assert.Equal(PaneKinds.Council, pane.Kind);
        Assert.Equal("Council", pane.Title);
    }

    [Fact]
    public void Without_a_list_the_pane_says_not_connected_and_lists_nothing()
    {
        var pane = new CouncilPaneViewModel(null);

        Assert.Equal(CouncilPaneViewModel.NotConnected, pane.StatusText);
        Assert.Empty(pane.Lines);
    }

    [Fact]
    public void An_empty_list_says_nothing_is_waiting_and_is_not_the_not_connected_text()
    {
        var pane = new CouncilPaneViewModel([]);

        Assert.Equal(CouncilPaneViewModel.NothingWaiting, pane.StatusText);
        Assert.Empty(pane.Lines);
    }

    [Fact]
    public void Each_escalation_gets_one_line_with_its_subject_option_count_and_deadline()
    {
        var pane = new CouncilPaneViewModel([Card("Ship the release"), Card("Hire a reviewer")]);

        Assert.Null(pane.StatusText);
        var lines = pane.Lines;
        Assert.Equal(2, lines.Count);
        Assert.Equal("Ship the release: 2 options, decide by 2026-11-22 09:00:00Z", lines[0]);
        Assert.StartsWith("Hire a reviewer: 2 options", lines[1], StringComparison.Ordinal);
    }
}
