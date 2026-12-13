using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Bazaar.Client.Focus;
using Bazaar.Client.Focus.Avalonia;
using Bazaar.Client.Motion.Avalonia;
using Bazaar.Client.Settings;

namespace Bazaar.Client.Shell;

/// <summary>
/// The desktop shell's layout (doc 100 section 2). Wide (window at least <see cref="CompactWidth"/>, default 1200 px): three columns,
/// the GC rail (fixed at <c>layout.sidebar.width.expanded</c>), the active chat in the centre, and the pane area (a tab strip over
/// one pane) sharing the rest with the chat but never narrower than <see cref="PanesMinWidth"/>. Compact: one column at a time, the
/// one whose region the <see cref="RegionMap"/> makes active (the chat until a region is chosen). The status bar spans the bottom in
/// both layouts unless <c>client.status_bar</c> turns it off.
/// <para>
/// Columns sit flush (no radius, no card). The rail and the pane area are on the surface colour, the chat on the base colour. While
/// <see cref="RailShowsBackdrop"/> is on, the rail and the panel under it are clear, so the window's material (Mica, acrylic or a
/// tinted translucent surface, doc 93) is the rail's surface; the chat and the pane area stay opaque in every case, since they carry
/// long text. Each
/// column is its region's container for the focus ring, which the shell attaches itself: the ring's hairline is the 1 px line
/// between columns, so neighbouring columns overlap by one pixel to share it, and the outer edges lie just outside the window.
/// </para>
/// <para>
/// The width is checked on every layout pass. Resizing changes which columns show and what <see cref="RegionMap.VisibleRegions"/>
/// says, and never changes <see cref="RegionMap.Active"/> (doc 41: resizing never moves focus). Only when the column that holds the
/// keyboard focus is hidden does the focus fall to the column that shows (doc 41 section 9: "focus stays where it was or falls to the
/// nearest pane"); it lands on the column itself, never on a text box, so the key layer stays in Normal mode. Use it from the UI
/// thread only.
/// </para>
/// </summary>
public sealed class ShellColumns : Panel, IDisposable
{
    /// <summary>The <see cref="Control.Name"/> of the rail column.</summary>
    public const string RailName = "shell-rail";

    /// <summary>The <see cref="Control.Name"/> of the chat column.</summary>
    public const string ChatName = "shell-chat";

    /// <summary>The <see cref="Control.Name"/> of the pane column.</summary>
    public const string PanesName = "shell-panes";

    /// <summary>The narrowest the pane area gets in the wide layout (doc 100 section 2).</summary>
    public const double PanesMinWidth = 420;

    // The rail width of doc 100 section 2 until the theme's layout.sidebar.width.expanded resolves; the token replaces it.
    private const double _fallbackRailWidth = 260;

    // Each column reaches one pixel past its edges, so neighbours share one ring hairline and the outer hairlines fall outside.
    private const double _overlap = 1;

    private readonly Border? _rail;
    private readonly Border? _chat;
    private readonly Border? _panes;
    private readonly List<IDisposable> _subscriptions = [];
    private IClientSettings? _settings;
    private Action<Action> _post = action => Dispatcher.UIThread.Post(action);
    private IDisposable? _ring;
    private double _railWidth = _fallbackRailWidth;
    private double _compactWidth = ShellLayoutSettings.DefaultCompactWidth;
    private FocusRegion _shown = FocusRegion.Chat;
    private bool _compact;
    private bool _railShowsBackdrop;
    private IDisposable? _panelBrush;
    private IDisposable? _railBrush;

    /// <summary>Lays out the columns. A null column is left out and the others take its space.</summary>
    /// <param name="rail">The GC rail.</param>
    /// <param name="chat">The active chat.</param>
    /// <param name="panes">The pane area: the tab strip over one pane.</param>
    /// <param name="statusBar">What the status bar shows; the key layer writes it.</param>
    /// <param name="regions">Which region has the keyboard; the key layer moves it and this layout follows it in compact.</param>
    public ShellColumns(Control? rail, Control? chat, Control? panes, StatusBarModel statusBar, RegionMap regions)
    {
        ArgumentNullException.ThrowIfNull(statusBar);
        ArgumentNullException.ThrowIfNull(regions);

        Regions = regions;
        StatusBar = new StatusBarView(statusBar);
        // The rail's brush follows RailShowsBackdrop (ApplyBackdrop below).
        _rail = Column(rail, RailName, FocusRegion.Rail, null);
        _chat = Column(chat, ChatName, FocusRegion.Chat, "color.background.base");
        _panes = Column(panes, PanesName, FocusRegion.Panes, "color.background.surface");
        Follow(FocusRegion.Rail, rail);
        Follow(FocusRegion.Chat, chat);
        Follow(FocusRegion.Panes, panes);
        ApplyBackdrop();

        // Child order sets the ring's drawing order: the chat's ring is drawn last, so its accent edge is never under a neighbour's
        // hairline, and the status bar sits over the one pixel the columns reach below the body.
        foreach (Border? column in new[] { _rail, _panes, _chat })
        {
            if (column is not null)
            {
                Children.Add(column);
            }
        }

        Children.Add(StatusBar);
        _shown = _chat is not null ? FocusRegion.Chat : _panes is not null ? FocusRegion.Panes : FocusRegion.Rail;
        _subscriptions.Add(ThemeBinding.BindLength(this, "layout.sidebar.width.expanded", width =>
        {
            _railWidth = width;
            InvalidateMeasure();
        }));
        Regions.ActiveChanged += OnActiveChanged;
    }

    // A region the head has not given a selectable follows whatever its column shows (doc 100 section 3.3): the pane tab in front,
    // the open chat. Each view joins by implementing ISelectableHost, so a tab switch needs no re-registration.
    private void Follow(FocusRegion region, Control? content)
    {
        if (content is not null && Regions.SelectableOf(region) is null)
        {
            Regions.Register(region, new PaneSelectable(content));
        }
    }

    /// <summary>The region map the columns are tagged for and follow.</summary>
    public RegionMap Regions { get; }

    /// <summary>The status bar along the bottom.</summary>
    public StatusBarView StatusBar { get; }

    /// <summary>The rail column, or null when the shell has no rail.</summary>
    public Border? RailColumn => _rail;

    /// <summary>The chat column, or null when the shell has no chat.</summary>
    public Border? ChatColumn => _chat;

    /// <summary>The pane column, or null when the shell has no panes.</summary>
    public Border? PanesColumn => _panes;

    /// <summary>True while the window is narrower than <see cref="CompactWidth"/> and one column shows at a time.</summary>
    public bool IsCompact => _compact;

    /// <summary>The column the compact layout shows (it keeps its value in the wide layout, for the next compact pass).</summary>
    public FocusRegion ShownRegion => _shown;

    /// <summary>The breakpoint in px (<c>client.compact_width_px</c>): narrower is compact. Values under 600 are raised to 600.</summary>
    public double CompactWidth
    {
        get => _compactWidth;
        set
        {
            double width = Math.Max(value, ShellLayoutSettings.MinCompactWidth);
            if (width != _compactWidth)
            {
                _compactWidth = width;
                InvalidateMeasure();
            }
        }
    }

    /// <summary>
    /// True while the window's chrome material may show through the rail (doc 93: "Mica or acrylic on window and rail"): the rail and
    /// the panel are then clear and the window's own background, the material, is the rail's surface. False draws the rail on
    /// <c>color.background.surface</c> and the panel on <c>color.background.base</c>, the opaque look. <see cref="ShellVisuals"/> sets it
    /// from the material policy, so reduce transparency, a refused backdrop or the person's opaque setting turn it off. The chat and
    /// the pane area are opaque either way.
    /// </summary>
    public bool RailShowsBackdrop
    {
        get => _railShowsBackdrop;
        set
        {
            if (value != _railShowsBackdrop)
            {
                _railShowsBackdrop = value;
                ApplyBackdrop();
            }
        }
    }

    /// <summary>Whether the status bar shows (<c>client.status_bar</c>).</summary>
    public bool StatusBarVisible
    {
        get => StatusBar.IsVisible;
        set => StatusBar.IsVisible = value;
    }

    /// <summary>
    /// Reads <c>client.compact_width_px</c> and <c>client.status_bar</c> from <paramref name="settings"/> now and whenever they change.
    /// The store raises changes on the thread that wrote them, so <paramref name="post"/> brings them to the UI thread.
    /// </summary>
    public void Follow(IClientSettings settings, Action<Action>? post = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (_settings is not null)
        {
            _settings.Changed -= OnSettingChanged;
        }

        _settings = settings;
        _post = post ?? (action => Dispatcher.UIThread.Post(action));
        ApplySettings();
        settings.Changed += OnSettingChanged;
    }

    public void Dispose()
    {
        Regions.ActiveChanged -= OnActiveChanged;
        if (_settings is not null)
        {
            _settings.Changed -= OnSettingChanged;
            _settings = null;
        }

        foreach (IDisposable subscription in _subscriptions)
        {
            subscription.Dispose();
        }

        _subscriptions.Clear();
        _ring?.Dispose();
        _ring = null;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _ring ??= FocusRing.Attach(Regions, this);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _ring?.Dispose();
        _ring = null;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = double.IsFinite(availableSize.Width) ? availableSize.Width : _compactWidth;
        double height = double.IsFinite(availableSize.Height) ? availableSize.Height : 0;
        UpdateMode(width);

        StatusBar.Measure(new Size(width, double.PositiveInfinity));
        double body = Math.Max(0, height - StatusHeight());
        foreach ((Border column, Rect rect) in Place(width, body))
        {
            column.Measure(rect.Size);
        }

        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double status = StatusHeight();
        double body = Math.Max(0, finalSize.Height - status);
        foreach ((Border column, Rect rect) in Place(finalSize.Width, body))
        {
            column.Arrange(rect);
        }

        StatusBar.Arrange(StatusBar.IsVisible ? new Rect(0, body, finalSize.Width, status) : default);
        return finalSize;
    }

    private double StatusHeight() => StatusBar.IsVisible ? StatusBar.DesiredSize.Height : 0;

    // Picks wide or compact for this width and shows the matching columns. Only what shows changes; the active region never does.
    // Visibility and the visible regions are written only when they change, so a steady layout pass changes nothing.
    private void UpdateMode(double width)
    {
        _compact = width < _compactWidth;
        if (_compact && Regions.Active is { } active && ColumnOf(active) is not null)
        {
            _shown = active;
        }

        Border? lostFocus = null;
        foreach (FocusRegion region in RegionMap.Order)
        {
            if (ColumnOf(region) is { } column)
            {
                bool visible = !_compact || region == _shown;
                if (column.IsVisible != visible)
                {
                    if (!visible && HoldsFocus(column))
                    {
                        lostFocus = column;
                    }

                    column.IsVisible = visible;
                }
            }
        }

        // The column with the keyboard focus went away: the focus falls to the column that shows instead of dropping to nothing.
        if (lostFocus is not null && ColumnOf(_shown) is { IsVisible: true } shownColumn)
        {
            shownColumn.Focusable = true;
            shownColumn.Focus(NavigationMethod.Unspecified);
        }

        FocusRegion[] regions = _compact ? [_shown] : [.. RegionMap.Order.Where(region => ColumnOf(region) is not null)];
        if (!regions.SequenceEqual(Regions.VisibleRegions))
        {
            Regions.SetVisibleRegions(regions);
        }
    }

    // Where each shown column goes. Wide: the rail at its fixed width, then the chat and the panes halving the rest, the panes never
    // under their minimum. Every rectangle reaches one pixel up and left (and right for the last column) past its share.
    private List<(Border Column, Rect Rect)> Place(double width, double body)
    {
        var placed = new List<(Border, Rect)>();
        if (_compact)
        {
            if (ColumnOf(_shown) is { } shown)
            {
                placed.Add((shown, Span(0, width, body, last: true)));
            }

            return placed;
        }

        double rail = _rail is null ? 0 : Math.Min(_railWidth, width);
        double rest = Math.Max(0, width - rail);
        double panes = _panes is null ? 0 : _chat is null ? rest : Math.Min(Math.Max(PanesMinWidth, rest / 2), rest);
        double chat = _chat is null ? 0 : rest - panes;
        var segments = new List<(Border Column, double Start, double End)>();
        if (_rail is not null) segments.Add((_rail, 0, rail));
        if (_chat is not null) segments.Add((_chat, rail, rail + chat));
        if (_panes is not null) segments.Add((_panes, rail + chat, width));
        for (int i = 0; i < segments.Count; i++)
        {
            placed.Add((segments[i].Column, Span(segments[i].Start, segments[i].End, body, last: i == segments.Count - 1)));
        }

        return placed;
    }

    private static Rect Span(double start, double end, double body, bool last) =>
        new(start - _overlap, -_overlap, Math.Max(0, end - start) + _overlap + (last ? _overlap : 0), body + (2 * _overlap));

    private bool HoldsFocus(Border column) =>
        TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Visual focused
        && (ReferenceEquals(focused, column) || column.IsVisualAncestorOf(focused));

    // Clear rail and panel while the window's material may show through them; the opaque tokens otherwise. The token bindings are
    // dropped while clear, or a resource change (attaching to the window, a theme switch) would paint the token back over the clear.
    private void ApplyBackdrop()
    {
        _panelBrush?.Dispose();
        _railBrush?.Dispose();
        _panelBrush = null;
        _railBrush = null;
        if (_railShowsBackdrop)
        {
            // Transparent, not null, so the clear rail still takes pointer input.
            Background = Brushes.Transparent;
            _rail?.Background = Brushes.Transparent;
            return;
        }

        _panelBrush = Bind(BackgroundProperty, this.GetResourceObservable("Bazaar.brush.color.background.base"));
        _railBrush = _rail?.Bind(BackgroundProperty, _rail.GetResourceObservable("Bazaar.brush.color.background.surface"));
    }

    private Border? ColumnOf(FocusRegion region) => region switch
    {
        FocusRegion.Rail => _rail,
        FocusRegion.Chat => _chat,
        _ => _panes,
    };

    // In compact the active region's column comes forward; wide shows every column already.
    private void OnActiveChanged(object? sender, EventArgs e)
    {
        if (_compact && Regions.Active is { } active && active != _shown && ColumnOf(active) is not null)
        {
            InvalidateMeasure();
        }
    }

    private void OnSettingChanged(object? sender, ClientSettingChangedEventArgs e)
    {
        if (e.Key is ShellLayoutSettings.CompactWidthKey or ShellLayoutSettings.StatusBarKey)
        {
            _post(ApplySettings);
        }
    }

    private void ApplySettings()
    {
        if (_settings is null)
        {
            return;
        }

        CompactWidth = ShellLayoutSettings.ParseCompactWidth(_settings.GetValue(ShellLayoutSettings.CompactWidthKey));
        StatusBarVisible = ShellLayoutSettings.ParseStatusBar(_settings.GetValue(ShellLayoutSettings.StatusBarKey));
    }

    // A column: flush (radius set to 0, so the ring keeps square corners), on its surface, marked as its region's container.
    private static Border? Column(Control? content, string name, FocusRegion region, string? backgroundToken)
    {
        if (content is null)
        {
            return null;
        }

        // Never a tab stop of its own. It becomes focusable only while a hidden column's focus falls to it (UpdateMode), so a click
        // anywhere else in it focuses what it focused before.
        var column = new Border { Name = name, Child = content, CornerRadius = new CornerRadius(0), ClipToBounds = true, IsTabStop = false };
        column.LostFocus += (_, e) =>
        {
            if (ReferenceEquals(e.Source, column))
            {
                column.Focusable = false;
            }
        };
        if (backgroundToken is not null)
        {
            ThemeBinding.BindBrush(column, BackgroundProperty, backgroundToken);
        }

        FocusRing.SetRegion(column, region);
        return column;
    }
}
