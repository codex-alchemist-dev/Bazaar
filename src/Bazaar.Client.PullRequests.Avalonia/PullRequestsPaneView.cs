using Avalonia.Controls;
using Avalonia.Media;
using Bazaar.Contracts.GitHub;

namespace Bazaar.Client.PullRequests;

/// <summary>
/// The body of the pull-requests pane: the notice, the PR list (<see cref="PullRequestListView"/>), one open button per row, and the
/// opened PR's summary (<see cref="PullRequestSummaryView"/>). It rebuilds when the view model reports a change.
/// </summary>
internal static class PullRequestsPaneView
{
    internal static StackPanel Create(PullRequestsPaneViewModel pane)
    {
        var body = new StackPanel { Spacing = 12 };
        Fill(body, pane);
        pane.PropertyChanged += (_, _) =>
        {
            body.Children.Clear();
            Fill(body, pane);
        };
        if (pane.IsConnected)
        {
            _ = pane.RefreshAsync();
        }

        return body;
    }

    private static void Fill(StackPanel body, PullRequestsPaneViewModel pane)
    {
        body.Children.Add(new TextBlock { Name = "PullRequestsNotice", Text = pane.Notice, TextWrapping = TextWrapping.Wrap });
        if (pane.List is not { } list)
        {
            return;
        }

        body.Children.Add(new PullRequestListView { DataContext = list });
        foreach (var row in list.Rows)
        {
            body.Children.Add(OpenButton(pane, row));
        }

        if (pane.Summary is { } summary)
        {
            body.Children.Add(new PullRequestSummaryView { DataContext = summary });
        }
    }

    private static Button OpenButton(PullRequestsPaneViewModel pane, PrListRow row)
    {
        var button = new Button { Name = "OpenPullRequest", Content = $"Open #{row.Number}: {row.Title}" };
        button.Click += (_, _) => _ = pane.OpenAsync(row);
        return button;
    }
}
