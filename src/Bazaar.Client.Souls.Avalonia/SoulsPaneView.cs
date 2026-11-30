using Avalonia.Controls;
using Avalonia.Media;

namespace Bazaar.Client.Souls;

/// <summary>
/// The body of the Souls pane. It shows the pane's notice and, once the profile loads, the <see cref="SoulProfileView"/> card. It
/// rebuilds when the view model reports a change.
/// </summary>
internal static class SoulsPaneView
{
    internal static StackPanel Create(SoulsPaneViewModel pane)
    {
        var body = new StackPanel { Spacing = 8 };
        Fill(body, pane);
        pane.PropertyChanged += (_, _) =>
        {
            body.Children.Clear();
            Fill(body, pane);
        };
        _ = pane.LoadAsync();
        return body;
    }

    private static void Fill(StackPanel body, SoulsPaneViewModel pane)
    {
        body.Children.Add(new TextBlock { Name = "SoulsNotice", Text = pane.Notice, TextWrapping = TextWrapping.Wrap });
        if (pane.Profile is { } profile)
        {
            body.Children.Add(new SoulProfileView { DataContext = profile });
        }
    }
}
