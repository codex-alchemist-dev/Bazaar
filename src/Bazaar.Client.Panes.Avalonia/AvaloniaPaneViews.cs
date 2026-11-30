using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Panes.Abstractions;

namespace Bazaar.Client.Panes.Avalonia;

/// <summary>
/// The generic fallback view and the title chrome every pane gets. Moved from Client.Core so any Avalonia head shares one
/// implementation; a head needs no factory argument for the registry.
/// </summary>
public static class AvaloniaPaneViews
{
    /// <summary>Builds the fallback view for <paramref name="pane"/>: the generic tree for a generic pane, a kind label otherwise.</summary>
    public static Control Create(IPaneViewModel pane) => pane switch
    {
        GenericPaneViewModel generic => WithTitle(generic.Title, Generic(generic)),
        _ => WithTitle(pane.Title, new TextBlock { Text = pane.Kind }),
    };

    /// <summary>
    /// Puts <paramref name="title"/> above <paramref name="body"/>. A dock, not a stack: the body gets the height left under the title, so a
    /// pane that scrolls (the chat list, the board) scrolls inside its card instead of growing past it.
    /// </summary>
    public static DockPanel WithTitle(string title, Control body)
    {
        var heading = new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, FontSize = 18, Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(heading, Dock.Top);
        return new DockPanel { Children = { heading, body } };
    }

    private static ScrollViewer Generic(GenericPaneViewModel generic)
    {
        var lines = new StackPanel { Spacing = 2 };
        foreach (var line in generic.Lines)
        {
            lines.Children.Add(new TextBlock { Text = line, FontFamily = new FontFamily("monospace") });
        }

        return new ScrollViewer { Content = lines };
    }
}
