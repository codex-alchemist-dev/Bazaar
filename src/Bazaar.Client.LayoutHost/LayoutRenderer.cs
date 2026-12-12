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

    /// <summary>The style class the selected tab button carries.</summary>
    public const string SelectedClass = "selected";

    private readonly PaneRegistry _registry;
    private readonly Action<string>? _report;
    private readonly Func<string, JsonElement>? _emptyModel;
    private readonly Func<string, Task<JsonElement>?>? _liveModel;
    private readonly Bazaar.Client.Abstractions.Panes.PaneRefresh? _refresh;

    /// <param name="registry">Builds each pane.</param>
    /// <param name="report">Receives pane build failures.</param>
    /// <param name="emptyModel">The valid empty model for a pane kind, used when the layout gives the pane none, so the pane shows its empty state and not an error.</param>
    /// <param name="liveModel">
    /// Reads a pane kind's model from the company server, or returns null when the head has no feed for that kind. A pane with a feed opens
    /// at once with its empty model and is rebuilt with the server's model when the read finishes, so the layout shows real data (doc 28, the
    /// start screen) and never blocks the window on the network.
    /// </param>
    public LayoutRenderer(PaneRegistry registry, Action<string>? report = null, Func<string, JsonElement>? emptyModel = null, Func<string, Task<JsonElement>?>? liveModel = null, Bazaar.Client.Abstractions.Panes.PaneRefresh? refresh = null)
    {
        ArgumentNullException.ThrowIfNull(registry);

        _registry = registry;
        _report = report;
        _emptyModel = emptyModel;
        _liveModel = liveModel;
        _refresh = refresh;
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
        // Many panes make a long strip: it scrolls sideways (mouse wheel or touchpad; a scroll bar would sit over the tab labels) and never wraps or clips a tab.
        var stripScroll = new ScrollViewer
        {
            Content = strip,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        };
        var stripFrame = new Border { Child = stripScroll, BorderThickness = new Avalonia.Thickness(0, 0, 0, 1) };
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
                // The key layer reads the selected tab through this class (SelectedTab, TryStepTab).
                tabs[i].Button.Classes.Set(SelectedClass, on);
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
                // The pane kind, so a head can bring this tab forward when a command asks for the pane (TrySelect).
                Tag = child.PaneKind,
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

    /// <summary>
    /// Brings forward the tab that shows <paramref name="paneKind"/> in a layout this renderer built under <paramref name="root"/>, as if
    /// the person had clicked it, so a head that opens a pane from a command keeps the tab strip instead of replacing the layout.
    /// Returns false when no tab shows that kind.
    /// </summary>
    public static bool TrySelect(Control root, string paneKind)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(paneKind);
        var tab = Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(root)
            .OfType<Button>()
            .FirstOrDefault(button => button.Name == TabName && string.Equals(button.Tag as string, paneKind, StringComparison.Ordinal));
        if (tab is null)
        {
            return false;
        }

        tab.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        return true;
    }

    /// <summary>The number of tabs in the first tab group under <paramref name="root"/> (doc 100 section 3.3, <c>gt</c>); 0 when there is none.</summary>
    public static int TabCount(Control root) => TabButtons(root).Count;

    /// <summary>The index of the selected tab in the first tab group under <paramref name="root"/>, or -1 when there is none.</summary>
    public static int SelectedTab(Control root)
    {
        var buttons = TabButtons(root);
        for (int i = 0; i < buttons.Count; i++)
        {
            if (buttons[i].Classes.Contains(SelectedClass))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>
    /// Brings forward tab <paramref name="index"/> (0-based) of the first tab group under <paramref name="root"/>, as a click would
    /// (<c>3gt</c> picks the third). Returns false when the index is out of range.
    /// </summary>
    public static bool TrySelectTab(Control root, int index)
    {
        var buttons = TabButtons(root);
        if (index < 0 || index >= buttons.Count)
        {
            return false;
        }

        buttons[index].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        return true;
    }

    /// <summary>
    /// Moves the selected tab of the first tab group under <paramref name="root"/> by <paramref name="delta"/>, wrapping at both ends
    /// (<c>gt</c> is +1, <c>gT</c> is -1). Returns false when there are no tabs.
    /// </summary>
    public static bool TryStepTab(Control root, int delta)
    {
        int count = TabCount(root);
        if (count == 0)
        {
            return false;
        }

        int from = Math.Max(SelectedTab(root), 0);
        return TrySelectTab(root, (((from + delta) % count) + count) % count);
    }

    // The tab buttons of the first tab group under root, in strip order; a nested group's buttons belong to that group, not this one.
    private static List<Button> TabButtons(Control root)
    {
        ArgumentNullException.ThrowIfNull(root);
        var group = root.Name == TabsName
            ? root
            : Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(root).OfType<Control>().FirstOrDefault(control => control.Name == TabsName);
        if (group is null)
        {
            return [];
        }

        return Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(group)
            .OfType<Button>()
            .Where(button => button.Name == TabName && NearestGroup(button) == group)
            .ToList();
    }

    private static Control? NearestGroup(Control control) =>
        Avalonia.LogicalTree.LogicalExtensions.GetLogicalAncestors(control).OfType<Control>().FirstOrDefault(ancestor => ancestor.Name == TabsName);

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
            Control view = _registry.CreateView(_registry.Create(descriptor));
            Task<JsonElement>? live = node.PaneConfig is null ? _liveModel?.Invoke(kind) : null;
            if (live is null)
            {
                return (Card(view), title);
            }

            var host = new ContentControl { Content = view, HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch, VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Stretch };
            _ = ShowLiveAsync(host, live, kind, title);
            _refresh?.Register(kind, () => _liveModel!(kind) is { } reload ? ShowLiveAsync(host, reload, kind, title) : Task.CompletedTask);
            return (Card(host), title);
        }
        catch (Exception ex)
        {
            _report?.Invoke($"layout: pane '{kind}' failed to build: {ex.Message}");
            return (Placeholder(kind, "This pane could not be built."), title);
        }
    }

    // Swaps the pane for one built from the server's model once the read finishes. A failed read keeps the empty pane and is reported.
    private async Task ShowLiveAsync(ContentControl host, Task<JsonElement> live, string kind, string title)
    {
        try
        {
            JsonElement model = await live.ConfigureAwait(false);
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
                host.Content = _registry.CreateView(_registry.Create(new PaneDescriptor(kind, title, string.Empty, model))));
        }
        catch (Exception ex)
        {
            _report?.Invoke($"layout: pane '{kind}' could not load its data: {ex.Message}");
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
