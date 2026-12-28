using Avalonia;
using Avalonia.Controls;
using Bazaar.Client.Motion.Avalonia;

namespace Bazaar.Client.PullRequests;

/// <summary>The PR list: refresh and paging. Opening a PR is the host's job; this view never merges.</summary>
public sealed partial class PullRequestListView : UserControl
{
    public PullRequestListView()
    {
        InitializeComponent();
        ThemeBinding.BindLength(Body, "space.lg", inset => Body.Margin = new Thickness(inset));
        RefreshButton.Click += (_, _) => _ = (DataContext as PullRequestListViewModel)?.RefreshAsync();
        MoreButton.Click += (_, _) => _ = (DataContext as PullRequestListViewModel)?.LoadMoreAsync();
    }
}
