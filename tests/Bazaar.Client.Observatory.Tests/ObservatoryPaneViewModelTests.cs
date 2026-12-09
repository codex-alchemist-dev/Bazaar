namespace Bazaar.Client.Observatory.Tests;

public sealed class ObservatoryPaneViewModelTests
{
    private sealed class Feed(params ObservatorySnapshot[] answers) : IObservatoryFeed
    {
        private int _next;

        public ValueTask<ObservatorySnapshot> ReadAsync(CancellationToken cancellationToken) => ValueTask.FromResult(answers[Math.Min(_next++, answers.Length - 1)]);
    }

    private static ObservatorySnapshot Cards() =>
        new(ObservatoryFeedStatus.Available, [new ObservatorySectionView("Usage today", [new ObservatoryRow("Calls", "3")])]);

    [Fact]
    public async Task Shows_the_servers_sections_in_order()
    {
        var pane = new ObservatoryPaneViewModel(new Feed(Cards()));
        var raised = 0;
        pane.Changed += (_, _) => raised++;

        await pane.RefreshAsync(TestContext.Current.CancellationToken);

        Assert.Equal(Bazaar.Contracts.Panes.PaneKinds.Observatory, pane.Kind);
        Assert.Equal(ObservatoryPaneState.Available, pane.State);
        Assert.Equal("1 sections", pane.StatusText);
        Assert.Equal("Usage today", Assert.Single(pane.Sections).Title);
        Assert.Equal(1, raised);
    }

    [Theory]
    [InlineData(ObservatoryFeedStatus.ModuleAbsent, ObservatoryPaneState.ModuleAbsent, "This server has no Observatory module.")]
    [InlineData(ObservatoryFeedStatus.Forbidden, ObservatoryPaneState.Forbidden, "The server refused this account.")]
    [InlineData(ObservatoryFeedStatus.Unreachable, ObservatoryPaneState.Unreachable, "The Observatory could not be reached. Try again.")]
    public async Task Says_why_there_are_no_figures(ObservatoryFeedStatus status, ObservatoryPaneState state, string text)
    {
        var pane = new ObservatoryPaneViewModel(new Feed(ObservatorySnapshot.Of(status)));

        await pane.RefreshAsync(TestContext.Current.CancellationToken);

        Assert.Equal(state, pane.State);
        Assert.Equal(text, pane.StatusText);
        Assert.Empty(pane.Sections);
    }

    [Fact]
    public async Task A_failed_refresh_keeps_the_figures_already_showing()
    {
        var pane = new ObservatoryPaneViewModel(new Feed(Cards(), ObservatorySnapshot.Of(ObservatoryFeedStatus.Unreachable)));
        await pane.RefreshAsync(TestContext.Current.CancellationToken);

        await pane.RefreshAsync(TestContext.Current.CancellationToken);

        Assert.Equal(ObservatoryPaneState.Available, pane.State);
        Assert.Single(pane.Sections);
    }

    [Fact]
    public async Task A_module_that_goes_away_clears_the_figures()
    {
        var pane = new ObservatoryPaneViewModel(new Feed(Cards(), ObservatorySnapshot.Of(ObservatoryFeedStatus.ModuleAbsent)));
        await pane.RefreshAsync(TestContext.Current.CancellationToken);

        await pane.RefreshAsync(TestContext.Current.CancellationToken);

        Assert.Equal(ObservatoryPaneState.ModuleAbsent, pane.State);
        Assert.Empty(pane.Sections);
    }
}
