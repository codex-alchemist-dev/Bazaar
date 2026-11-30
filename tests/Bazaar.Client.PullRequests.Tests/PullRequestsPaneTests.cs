using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Contracts.GitHub;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.PullRequests.Tests;

/// <summary>The pull-requests pane: it lists the server's PRs, opens a summary, and never merges from the desktop.</summary>
public sealed class PullRequestsPaneTests
{
    private static PaneDescriptor Descriptor() => new(PaneKinds.PullRequests, "Pull requests", "", JsonElement.Parse("{}"));

    private static Window Show(Control content)
    {
        var window = new Window { Width = 400, Height = 900, Content = content };
        window.Show();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        return window;
    }

    [Fact]
    public void The_module_registers_the_pane_and_names_its_command()
    {
        var registry = PaneRegistry.Compose([new PullRequestsPaneModule()]);

        Assert.True(registry.Contains(PaneKinds.PullRequests));
        Assert.Equal("nav.pulls", Assert.Single(PullRequestsPaneModule.Commands).Id);
    }

    [Fact]
    public async Task Without_a_client_the_pane_says_it_is_not_connected_and_opens_nothing()
    {
        var pane = new PullRequestsPaneViewModel(Descriptor(), client: null);

        await pane.RefreshAsync(TestContext.Current.CancellationToken);
        await pane.OpenAsync(Rig.Row(), TestContext.Current.CancellationToken);

        Assert.False(pane.IsConnected);
        Assert.Equal(PullRequestsPaneViewModel.NotConnectedText, pane.Notice);
        Assert.Null(pane.List);
        Assert.Null(pane.Summary);
    }

    [Fact]
    public async Task Lists_the_rows_and_opens_a_summary_that_cannot_merge()
    {
        var client = new FakePullRequestClient();
        client.Lists.Add(new PrListReply([Rig.Row()], null));
        client.Summaries.Enqueue(Rig.Summary());
        var pane = new PullRequestsPaneViewModel(Descriptor(), client);

        await pane.RefreshAsync(TestContext.Current.CancellationToken);
        Assert.Single(pane.List!.Rows);

        await pane.OpenAsync(Rig.Row(), TestContext.Current.CancellationToken);

        Assert.Equal("Adds the widget.", pane.Summary!.Summary);
        Assert.False(pane.Summary.CanMerge);
        Assert.Empty(client.MergeRequests);
        Assert.Empty(client.ReviewRequests);
    }

    [AvaloniaFact]
    public void The_view_shows_the_not_connected_notice_and_no_list()
    {
        var registry = PaneRegistry.Compose([new PullRequestsPaneModule()]);
        var pane = Assert.IsType<PullRequestsPaneViewModel>(registry.Create(Descriptor()));
        Assert.True(registry.TryBuildView(pane, out var view));

        var window = Show(Assert.IsAssignableFrom<Control>(view));

        Assert.Equal(PullRequestsPaneViewModel.NotConnectedText, window.GetVisualDescendants().OfType<TextBlock>().First(t => t.Name == "PullRequestsNotice").Text);
        Assert.Empty(window.GetVisualDescendants().OfType<PullRequestListView>());
    }

    [AvaloniaFact]
    public async Task The_view_lists_the_rows_and_shows_the_summary_after_an_open()
    {
        var client = new FakePullRequestClient();
        client.Lists.Add(new PrListReply([Rig.Row()], null));
        client.Summaries.Enqueue(Rig.Summary());
        var registry = PaneRegistry.Compose([new PullRequestsPaneModule()], new PaneModuleContext().With<IPullRequestClient>(client));
        var pane = Assert.IsType<PullRequestsPaneViewModel>(registry.Create(Descriptor()));
        Assert.True(registry.TryBuildView(pane, out var view));

        var window = Show(Assert.IsAssignableFrom<Control>(view));

        Assert.Single(window.GetVisualDescendants().OfType<PullRequestListView>());
        var open = window.GetVisualDescendants().OfType<Button>().First(b => b.Name == "OpenPullRequest");
        Assert.Equal("Open #42: Add widget", open.Content);
        Assert.Empty(window.GetVisualDescendants().OfType<PullRequestSummaryView>());

        open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        Assert.Single(window.GetVisualDescendants().OfType<PullRequestSummaryView>());
        Assert.Empty(client.MergeRequests);
    }
}
