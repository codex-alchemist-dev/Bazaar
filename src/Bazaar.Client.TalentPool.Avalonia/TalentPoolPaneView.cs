using Avalonia.Controls;
using Avalonia.Media;

namespace Bazaar.Client.TalentPool.Avalonia;

/// <summary>
/// The body of the Talent Pool pane. It shows the pane's notice and one <see cref="ToolGrantCardView"/> per waiting grant, and
/// rebuilds when the view model reports a change (the list loads in the background).
/// </summary>
internal static class TalentPoolPaneView
{
    internal static StackPanel Create(TalentPoolPaneViewModel pane)
    {
        var body = new StackPanel { Spacing = 12 };
        Fill(body, pane);
        pane.PropertyChanged += (_, _) =>
        {
            body.Children.Clear();
            Fill(body, pane);
        };
        _ = pane.LoadAsync();
        return body;
    }

    private static void Fill(StackPanel body, TalentPoolPaneViewModel pane)
    {
        body.Children.Add(new TextBlock { Name = "TalentPoolNotice", Text = pane.Notice, TextWrapping = TextWrapping.Wrap });
        foreach (var card in pane.Cards)
        {
            body.Children.Add(new ToolGrantCardView { DataContext = card });
        }
    }
}
