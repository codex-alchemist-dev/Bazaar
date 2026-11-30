using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Bazaar.Client.Layout;
using Bazaar.Client.Motion.Avalonia;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.LayoutHost;

/// <summary>
/// Builds the control tree for a placed layout (doc 41 section 7: build the tree in code from the layout document through the
/// module registry, never XAML from user data). A pane that fails to build, or a node the head cannot place, becomes a
/// placeholder card for that node only, so one bad pane never blanks the window.
/// </summary>
public sealed class LayoutRenderer
{
    /// <summary>The <see cref="Control.Name"/> of every placeholder card.</summary>
    public const string PlaceholderName = "layout-placeholder";

    /// <summary>The <see cref="Control.Name"/> of a tab group's root.</summary>
    public const string TabsName = "layout-tabs";

    /// <summary>The <see cref="Control.Name"/> of each tab button.</summary>
    public const string TabName = "layout-tab";

    private readonly PaneRegistry _registry;
    private readonly Action<string>? _report;
    private readonly Func<string, JsonElement>? _emptyModel;

    /// <param name="registry">Builds each pane.</param>
    /// <param name="report">Receives pane build failures.</param>
    /// <param name="emptyModel">The valid empty model for a pane kind, used when the layout gives the pane none, so the pane shows its empty state and not an error.</param>
    public LayoutRenderer(PaneRegistry registry, Action<string>? report = null, Func<string, JsonElement>? emptyModel = null)
    {
        ArgumentNullException.ThrowIfNull(registry);

        _registry = registry;
        _report = report;
        _emptyModel = emptyModel;
    }

    public Control Render(PlacedNode node)
    {
        ArgumentNullException.ThrowIfNull(node);

        return Place(node);
    }

    private Control Place(PlacedNode node) => node.Kind switch
    {
        PlacedKind.Row => Container(node, Avalonia.Layout.Orientation.Horizontal),
        PlacedKind.Column or PlacedKind.Stack => Container(node, Avalonia.Layout.Orientation.Vertical),
        PlacedKind.Tabs => Tabs(node),
        PlacedKind.Pane => Pane(node),
        _ => Placeholder(node.PaneKind ?? node.PaneId ?? "unknown", "No module provides this pane."),
    };

    private StackPanel Container(PlacedNode node, Avalonia.Layout.Orientation orientation)
    {
        var panel = new StackPanel { Orientation = orientation };
        ThemeBinding.BindLength(panel, "space.md", gap => panel.Spacing = gap);
        foreach (PlacedNode child in node.Children)
        {
            panel.Children.Add(Place(child));
        }

        return panel;
    }

    /// <summary>
    /// The pane tabs (doc 41 section 4.9, doc 93): a strip of named tabs across the top on the surface colour, the chosen tab in the
    /// primary text colour over an accent underline, the rest in the secondary colour; the chosen pane fills the rest of the window
    /// and scrolls on its own. Colours, spacing and radii are theme tokens, so a theme switch restyles it live.
    /// </summary>
    private Grid Tabs(PlacedNode node)
    {
        var root = new Grid { Name = TabsName, RowDefinitions = new RowDefinitions("Auto,*") };
        ThemeBinding.BindBrush(root, Panel.BackgroundProperty, "color.background.base");

        var strip = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal };
        var stripFrame = new Border { Child = strip, BorderThickness = new Avalonia.Thickness(0, 0, 0, 1) };
        ThemeBinding.BindBrush(stripFrame, Border.BackgroundProperty, "color.background.surface");
        ThemeBinding.BindBrush(stripFrame, Border.BorderBrushProperty, "color.border.default");
        ThemeBinding.BindLength(stripFrame, "space.sm", pad => stripFrame.Padding = new Avalonia.Thickness(pad, pad, pad, 0));
        ThemeBinding.BindLength(strip, "space.xs", gap => strip.Spacing = gap);
        Grid.SetRow(stripFrame, 0);

        var body = new ContentControl { HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch, VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Stretch };
        Grid.SetRow(body, 1);

        var tabs = new List<(Button Button, TextBlock Label, Border Underline, ScrollViewer Content)>();
        void Select(int index)
        {
            for (int i = 0; i < tabs.Count; i++)
            {
                bool on = i == index;
                ThemeBinding.BindBrush(tabs[i].Label, TextBlock.ForegroundProperty, on ? "color.text.primary" : "color.text.secondary");
                tabs[i].Label.FontWeight = on ? FontWeight.SemiBold : FontWeight.Normal;
                tabs[i].Underline.IsVisible = on;
            }

            body.Content = tabs[index].Content;
        }

        foreach (PlacedNode child in node.Children)
        {
            (Control content, string title) = Build(child);
            var label = new TextBlock { Text = title, FontSize = 14, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
            var underline = new Border { Height = 2, Margin = new Avalonia.Thickness(0, 6, 0, 0) };
            ThemeBinding.BindBrush(underline, Border.BackgroundProperty, "color.accent.default");
            var button = new Button
            {
                Content = new StackPanel { Children = { label, underline } },
                Background = Brushes.Transparent,
                BorderThickness = new Avalonia.Thickness(0),
                Padding = new Avalonia.Thickness(12, 8, 12, 0),
                Focusable = true,
                Name = TabName,
            };
            AutomationProperties.SetName(button, title);
            int index = tabs.Count;
            button.Click += (_, _) => Select(index);
            tabs.Add((button, label, underline, new ScrollViewer { Content = content, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled }));
            strip.Children.Add(button);
        }

        root.Children.Add(stripFrame);
        root.Children.Add(body);
        if (tabs.Count > 0)
        {
            Select(0);
        }

        return root;
    }

    private Control Pane(PlacedNode node)
    {
        var (control, title) = Build(node);
        _ = title;
        return control;
    }

    private (Control Content, string Title) Build(PlacedNode node)
    {
        if (node.Kind != PlacedKind.Pane)
        {
            return (Place(node), PaneTitles.For(node.PaneKind ?? node.PaneId ?? "tab"));
        }

        string kind = node.PaneKind!;
        string title = PaneTitles.For(kind);
        try
        {
            JsonElement model = node.PaneConfig ?? _emptyModel?.Invoke(kind) ?? JsonElement.Parse("{}");
            var descriptor = new PaneDescriptor(kind, title, string.Empty, model);
            return (Card(_registry.CreateView(_registry.Create(descriptor))), title);
        }
        catch (Exception ex)
        {
            _report?.Invoke($"layout: pane '{kind}' failed to build: {ex.Message}");
            return (Placeholder(kind, "This pane could not be built."), title);
        }
    }

    // A pane body sits in a card on the surface colour with the medium radius and large padding (doc 93, type, spacing and shape).
    /// <summary>Wraps a pane body in the card chrome the layout gives every pane.</summary>
    public static Border Card(Control body)
    {
        var card = new Border { Child = body, BorderThickness = new Avalonia.Thickness(1) };
        ThemeBinding.BindBrush(card, Border.BackgroundProperty, "color.background.surface");
        ThemeBinding.BindBrush(card, Border.BorderBrushProperty, "color.border.default");
        ThemeBinding.BindRadius(card, "radius.md");
        ThemeBinding.BindLength(card, "space.lg", pad => card.Padding = new Avalonia.Thickness(pad));
        ThemeBinding.BindLength(card, "space.lg", gap => card.Margin = new Avalonia.Thickness(gap));
        return card;
    }

    private static Border Placeholder(string what, string reason) => new()
    {
        Name = PlaceholderName,
        Padding = new Avalonia.Thickness(16),
        Child = new TextBlock { Text = $"{PaneTitles.For(what)}: {reason}", TextWrapping = TextWrapping.Wrap },
    };
}
