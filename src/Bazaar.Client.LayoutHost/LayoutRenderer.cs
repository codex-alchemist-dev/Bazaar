using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Media;
using Bazaar.Client.Icons.Avalonia;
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
    /// The pane tabs (doc 41 section 4.9, doc 100 section 2): a 40 px strip (<c>layout.tabstrip.height</c>) on the surface colour over one
    /// pane at a time. Each tab is the pane kind's line icon (<see cref="PaneIcons"/>) and its title; the chosen tab is in the primary
    /// text colour over a 2 px accent underline, the rest in the secondary colour, and hover takes the state colour. A long strip
    /// scrolls sideways (wheel or touchpad), fades on whichever edge hides tabs, and keeps the chosen tab in view, so no tab is ever
    /// clipped without showing it. The pane below sits flush in the pane area. Colours, sizes and spacing are theme tokens, so a theme
    /// switch restyles it live.
    /// </summary>
    private Grid Tabs(PlacedNode node)
    {
        var root = new Grid { Name = TabsName, RowDefinitions = new RowDefinitions("Auto,*") };
        ThemeBinding.BindBrush(root, Panel.BackgroundProperty, "color.background.surface");

        var strip = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal };
        // A scroll bar would sit over the tab labels, so it is hidden; the edge fades show what is clipped instead.
        var stripScroll = new ScrollViewer
        {
            Content = strip,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        };
        ThemeBinding.BindLength(strip, "space.sm", pad => strip.Margin = new Avalonia.Thickness(pad, 0));
        var fadeStart = EdgeFade(towardEnd: false);
        var fadeEnd = EdgeFade(towardEnd: true);
        var stripArea = new Grid { Children = { stripScroll, fadeStart, fadeEnd } };
        var stripFrame = new Border { Child = stripArea, BorderThickness = new Avalonia.Thickness(0, 0, 0, 1) };
        ThemeBinding.BindBrush(stripFrame, Border.BackgroundProperty, "color.background.surface");
        ThemeBinding.BindBrush(stripFrame, Border.BorderBrushProperty, "color.border.subtle");
        ThemeBinding.BindLength(stripFrame, "layout.tabstrip.height", height => stripFrame.Height = height);
        Grid.SetRow(stripFrame, 0);

        var body = new ContentControl { HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch, VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Stretch };
        Grid.SetRow(body, 1);

        var tabs = new List<(Grid Slot, Button Button, StackPanel Face, Border Underline, ScrollViewer Content)>();
        int selected = -1;
        void Select(int index)
        {
            selected = index;
            for (int i = 0; i < tabs.Count; i++)
            {
                bool on = i == index;
                // The icon and the title share the face's foreground, so both follow the selection.
                ThemeBinding.BindBrush(tabs[i].Face, TextElement.ForegroundProperty, on ? "color.text.primary" : "color.text.secondary");
                tabs[i].Underline.IsVisible = on;
                // The key layer reads the selected tab through this class (SelectedTab, TryStepTab).
                tabs[i].Button.Classes.Set(SelectedClass, on);
            }

            body.Content = tabs[index].Content;
            tabs[index].Slot.BringIntoView();
        }

        foreach (PlacedNode child in node.Children)
        {
            // The strip names each tab's pane (icon and title), so the body below leaves the title out (doc 100 section 2).
            (Control content, string title) = Build(child, inTab: true);
            var slot = Tab(title, PaneIcons.For(child.PaneKind), out Button button, out StackPanel face, out Border underline);
            // The pane kind, so a head can bring this tab forward when a command asks for the pane (TrySelect).
            button.Tag = child.PaneKind;
            int index = tabs.Count;
            button.Click += (_, _) => Select(index);
            tabs.Add((slot, button, face, underline, new ScrollViewer { Content = content, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled }));
            strip.Children.Add(slot);
        }

        // The fades follow the scroll position; a resize brings the chosen tab back into view.
        void UpdateFades()
        {
            double hidden = stripScroll.Extent.Width - stripScroll.Viewport.Width;
            fadeStart.IsVisible = stripScroll.Offset.X > _fadeTolerance;
            fadeEnd.IsVisible = hidden - stripScroll.Offset.X > _fadeTolerance;
        }

        stripScroll.PropertyChanged += (_, e) =>
        {
            if (e.Property == ScrollViewer.OffsetProperty)
            {
                UpdateFades();
            }
            else if (e.Property == ScrollViewer.ViewportProperty || e.Property == ScrollViewer.ExtentProperty)
            {
                UpdateFades();
                if (selected >= 0)
                {
                    tabs[selected].Slot.BringIntoView();
                }
            }
        };
        // A plain mouse wheel only scrolls up and down; on the strip it scrolls sideways.
        stripScroll.AddHandler(InputElement.PointerWheelChangedEvent, (_, e) =>
        {
            double hidden = stripScroll.Extent.Width - stripScroll.Viewport.Width;
            // A sideways swipe (touchpad) is the scroll viewer's own; only a plain up-and-down wheel is turned sideways here.
            if (hidden <= 0 || e.Delta.Y == 0 || e.Delta.X != 0)
            {
                return;
            }

            stripScroll.Offset = new Avalonia.Vector(Math.Clamp(stripScroll.Offset.X - (e.Delta.Y * _wheelStep), 0, hidden), 0);
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);

        root.Children.Add(stripFrame);
        root.Children.Add(body);
        if (tabs.Count > 0)
        {
            Select(0);
        }

        UpdateFades();
        return root;
    }

    // How far the strip moves per wheel notch, in px.
    private const double _wheelStep = 48;

    // Offsets this close to an end count as at the end, so rounding never leaves a fade over a fully shown tab.
    private const double _fadeTolerance = 0.5;

    // One tab: a quiet button holding the icon and the title, with the accent underline under it at the strip's bottom edge.
    private static Grid Tab(string title, Bazaar.Client.Icons.IconKind? icon, out Button button, out StackPanel face, out Border underline)
    {
        var label = new TextBlock { Text = title, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
        label.Bind(TextBlock.FontSizeProperty, label.GetResourceObservable("Bazaar.font.size.body"));
        face = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
        StackPanel captured = face;
        ThemeBinding.BindLength(face, "space.sm", gap => captured.Spacing = gap);
        if (icon is { } kind)
        {
            // The icon is the large spacing step (16 px) square, beside the body text's 14 px.
            var glyph = new BazaarIcon { Kind = kind, IsDecorative = true, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
            ThemeBinding.BindLength(glyph, "space.lg", size => glyph.Size = size);
            face.Children.Add(glyph);
        }

        face.Children.Add(label);
        button = new Button
        {
            Content = face,
            Focusable = true,
            Name = TabName,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch,
            VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        button.Classes.Add(_subtleClass);
        Button capturedButton = button;
        ThemeBinding.BindLength(button, "space.xs", gap => capturedButton.Margin = new Avalonia.Thickness(0, gap, 0, gap));
        ThemeBinding.BindLength(button, "space.md", pad => capturedButton.Padding = new Avalonia.Thickness(pad, 0));
        AutomationProperties.SetName(button, title);

        underline = new Border { IsVisible = false };
        Border capturedUnderline = underline;
        // The selection underline is as thick as the focus ring (2 px): both mark where the person is.
        ThemeBinding.BindLength(underline, "focus.ring.width", height => capturedUnderline.Height = height);
        ThemeBinding.BindBrush(underline, Border.BackgroundProperty, "color.accent.default");
        ThemeBinding.BindLength(underline, "space.sm", inset => capturedUnderline.Margin = new Avalonia.Thickness(inset, 0));
        var slot = new Grid { RowDefinitions = new RowDefinitions("*,Auto"), Children = { button, underline } };
        Grid.SetRow(underline, 1);
        return slot;
    }

    // The style class of the quiet button: no fill at rest, the state colours on hover and press (doc 101 section 3).
    private const string _subtleClass = "subtle";

    // A strip-coloured gradient over the edge that hides tabs. It never takes the pointer, so the tab under it stays clickable.
    private static Border EdgeFade(bool towardEnd)
    {
        var fade = new Border
        {
            IsHitTestVisible = false,
            IsVisible = false,
            HorizontalAlignment = towardEnd ? Avalonia.Layout.HorizontalAlignment.Right : Avalonia.Layout.HorizontalAlignment.Left,
        };
        ThemeBinding.BindLength(fade, "space.xl", width => fade.Width = width);
        fade.GetResourceObservable("Bazaar.color.background.surface").Subscribe(new ColourObserver(colour =>
        {
            var clear = new Color(0, colour.R, colour.G, colour.B);
            fade.Background = new LinearGradientBrush
            {
                StartPoint = new Avalonia.RelativePoint(0, 0.5, Avalonia.RelativeUnit.Relative),
                EndPoint = new Avalonia.RelativePoint(1, 0.5, Avalonia.RelativeUnit.Relative),
                GradientStops = { new GradientStop(towardEnd ? clear : colour, 0), new GradientStop(towardEnd ? colour : clear, 1) },
            };
        }));
        return fade;
    }

    private sealed class ColourObserver(Action<Color> apply) : IObserver<object?>
    {
        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }

        public void OnNext(object? value)
        {
            if (value is Color colour) apply(colour);
        }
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
        // A pane outside a tab group has no strip to name it, so its body keeps its title.
        var (control, title) = Build(node, inTab: false);
        _ = title;
        return control;
    }

    private (Control Content, string Title) Build(PlacedNode node, bool inTab)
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
            Control view = View(_registry.Create(descriptor), inTab);
            Task<JsonElement>? live = node.PaneConfig is null ? _liveModel?.Invoke(kind) : null;
            if (live is null)
            {
                return (Flush(view), title);
            }

            var host = new ContentControl { Content = view, HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch, VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Stretch };
            _ = ShowLiveAsync(host, live, kind, title, inTab);
            _refresh?.Register(kind, () => _liveModel!(kind) is { } reload ? ShowLiveAsync(host, reload, kind, title, inTab) : Task.CompletedTask);
            return (Flush(host), title);
        }
        catch (Exception ex)
        {
            _report?.Invoke($"layout: pane '{kind}' failed to build: {ex.Message}");
            return (Placeholder(kind, "This pane could not be built."), title);
        }
    }

    // Swaps the pane for one built from the server's model once the read finishes. A failed read keeps the empty pane and is reported.
    private async Task ShowLiveAsync(ContentControl host, Task<JsonElement> live, string kind, string title, bool inTab)
    {
        try
        {
            JsonElement model = await live.ConfigureAwait(false);
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
                host.Content = View(_registry.Create(new PaneDescriptor(kind, title, string.Empty, model)), inTab));
        }
        catch (Exception ex)
        {
            _report?.Invoke($"layout: pane '{kind}' could not load its data: {ex.Message}");
        }
    }

    // A tab's body is the pane alone, since the strip already shows its title; a pane placed on its own keeps the title above it.
    private Control View(Bazaar.Client.Abstractions.Panes.IPaneViewModel pane, bool inTab) =>
        inTab ? _registry.CreateBody(pane) : _registry.CreateView(pane);

    /// <summary>
    /// Wraps a pane body the way the layout places every pane (doc 101 section 1.1, hierarchy decides shape): flush in the pane area,
    /// with no fill, border or radius of its own, and the large spacing step around the content so it does not touch the edges.
    /// </summary>
    public static Border Flush(Control body)
    {
        var pane = new Border { Child = body };
        ThemeBinding.BindLength(pane, "space.xl", pad => pane.Padding = new Avalonia.Thickness(pad));
        return pane;
    }

    /// <summary>
    /// Wraps a body in a raised card (surface fill, hairline, medium radius). Panes no longer use it (they sit flush, see
    /// <see cref="Flush"/>); it stays for callers that place a card of their own.
    /// </summary>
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
