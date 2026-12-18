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
    public static Control Create(IPaneViewModel pane) => WithTitle(pane.Title, CreateBody(pane));

    /// <summary>
    /// Builds the fallback body for <paramref name="pane"/> without the title: for a host that already names the pane, such as the
    /// desktop tab strip (doc 100 section 2), so the name is not shown twice.
    /// </summary>
    public static Control CreateBody(IPaneViewModel pane)
    {
        ArgumentNullException.ThrowIfNull(pane);

        return pane is GenericPaneViewModel generic ? Generic(generic) : new TextBlock { Text = pane.Kind };
    }

    /// <summary>
    /// Puts <paramref name="title"/> above <paramref name="body"/>. Hosts use it where nothing else names the pane, such as a phone page
    /// or a pane outside a tab group; a tab already names its pane, so a tab body leaves it out (<see cref="PaneRegistryViews.CreateBody"/>).
    /// </summary>
    public static Grid WithTitle(string title, Control body)
    {
        // The body takes the rest of the height, so a pane that draws (the Constellation) fills the space it is given. Where the
        // parent measures without a height limit (a scroll viewer), the body keeps its own height, as it did in a stack.
        var titleText = new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, FontSize = 18, Margin = new global::Avalonia.Thickness(0, 0, 0, 8) };
        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        Grid.SetRow(body, 1);
        grid.Children.Add(titleText);
        grid.Children.Add(body);
        return grid;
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
