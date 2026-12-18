using Avalonia;
using Avalonia.Animation;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Bazaar.Client.Motion;

namespace Bazaar.Client.Motion.Avalonia;

/// <summary>
/// The shared list row (doc 101 section 6, doc 100 section 4: list rows 44 px). At least <c>layout.listrow.height</c> tall, it holds an
/// optional leading control (an avatar or an icon), the title (primary text, body size, one line with an ellipsis), an optional
/// secondary line (secondary text, small size, ellipsis) and optional trailing meta (a caption or a pill). It flushes to its pane: no
/// radius. Hover fills it with <c>color.state.hover</c>, a press with <c>color.state.pressed</c>; selection (<see cref="IsSelected"/>,
/// or <see cref="ThemeVisuals.SetSelected"/>) fills it with <c>color.state.selected</c> and shows a 2 px <c>color.accent.default</c> bar
/// on its left edge, so the row never shifts when selection moves. The fill eases over <c>motion.duration.hover</c>, and changes at once
/// under reduced motion. A selected row also has the <c>:selected</c> pseudo-class.
/// </summary>
public sealed class ListRow : Border
{
    /// <summary>Whether the row is the selected one of its list.</summary>
    public static readonly StyledProperty<bool> IsSelectedProperty = AvaloniaProperty.Register<ListRow, bool>(nameof(IsSelected));

    // At rest the row is see-through but still takes the pointer, so hover reaches it over empty space. Not a theme colour.
    private static readonly IBrush _clear = new ImmutableSolidColorBrush(Color.FromUInt32(0));

    private readonly Border _bar;
    private readonly List<IDisposable> _easeWatch = [];
    private MotionSettings? _motion;
    private IDisposable? _fill;
    private string? _fillToken;
    private bool _hover;
    private bool _pressed;

    /// <summary>Builds a row; <see cref="ThemeVisuals.ListRow"/> is the usual way in.</summary>
    public ListRow(string title, string? secondary = null, Control? leading = null, Control? trailing = null)
    {
        ArgumentNullException.ThrowIfNull(title);
        TitleText = new TextBlock { Text = title, FontSize = ThemeVisuals.BodySize, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
        ThemeBinding.BindLength(TitleText, "font.size.body", size => TitleText.FontSize = size);
        ThemeBinding.BindBrush(TitleText, TextBlock.ForegroundProperty, "color.text.primary");
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { TitleText } };
        if (secondary is not null)
        {
            SecondaryText = new TextBlock { Text = secondary, FontSize = ThemeVisuals.LabelSize, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
            ThemeBinding.BindLength(SecondaryText, "font.size.small", size => SecondaryText.FontSize = size);
            ThemeBinding.BindBrush(SecondaryText, TextBlock.ForegroundProperty, "color.text.secondary");
            texts.Children.Add(SecondaryText);
        }

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        ThemeBinding.BindLength(grid, "space.md", x => grid.ColumnSpacing = x);
        if (leading is not null)
        {
            leading.VerticalAlignment = VerticalAlignment.Center;
            grid.Children.Add(leading);
        }

        Grid.SetColumn(texts, 1);
        grid.Children.Add(texts);
        if (trailing is not null)
        {
            trailing.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(trailing, 2);
            grid.Children.Add(trailing);
        }

        var content = new Border { Child = grid };
        ThemeBinding.BindPadding(content, "space.md", "space.xs");
        _bar = new Border { Width = ThemeVisuals.StrokeWidth, HorizontalAlignment = HorizontalAlignment.Left, IsVisible = false, IsHitTestVisible = false };
        ThemeBinding.BindBrush(_bar, Border.BackgroundProperty, "color.accent.default");
        Child = new Panel { Children = { content, _bar } };
        ThemeBinding.BindLength(this, "layout.listrow.height", h => MinHeight = h);
        AutomationProperties.SetName(this, title);
        Background = _clear;

        PointerEntered += (_, _) => { _hover = true; Refresh(); };
        PointerExited += (_, _) => { _hover = false; _pressed = false; Refresh(); };
        PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            {
                _pressed = true;
                Refresh();
            }
        };
        PointerReleased += (_, _) => { _pressed = false; Refresh(); };
        PointerCaptureLost += (_, _) => { _pressed = false; Refresh(); };
        AttachedToVisualTree += (_, _) => Attach();
        DetachedFromVisualTree += (_, _) => Detach();
    }

    /// <summary>Whether the row is the selected one of its list.</summary>
    public bool IsSelected
    {
        get => GetValue(IsSelectedProperty);
        set => SetValue(IsSelectedProperty, value);
    }

    /// <summary>The title line.</summary>
    public TextBlock TitleText { get; }

    /// <summary>The secondary line, or null when the row has none.</summary>
    public TextBlock? SecondaryText { get; }

    /// <summary>The colour token the row is filled with now, or null at rest (for tests and screens that mirror the state).</summary>
    public string? FillToken => _fillToken;

    /// <summary>True while the accent bar shows.</summary>
    public bool ShowsSelectionBar => _bar.IsVisible;

    /// <summary>
    /// How far the accent bar sits in from the row's left edge; 0 by default. A list that runs flush under a region's focus ring sets the
    /// ring's width here, so the ring drawn over its edge never hides the bar.
    /// </summary>
    public double BarInset
    {
        get => _bar.Margin.Left;
        set => _bar.Margin = new Thickness(Math.Max(0, value), 0, 0, 0);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsSelectedProperty)
        {
            PseudoClasses.Set(":selected", IsSelected);
            _bar.IsVisible = IsSelected;
            Refresh();
        }
    }

    private void Refresh()
    {
        var token = IsSelected ? "color.state.selected" : _pressed ? "color.state.pressed" : _hover ? "color.state.hover" : null;
        if (token == _fillToken) return;
        _fillToken = token;
        _fill?.Dispose();
        _fill = null;
        if (token is null)
        {
            Background = _clear;
            return;
        }

        _fill = this.Bind(BackgroundProperty, this.GetResourceObservable("Bazaar.brush." + token));
    }

    // While in a window the row follows the motion level, the theme's reducedMotion flag and its hover duration live.
    private void Attach()
    {
        Detach();
        _motion = MotionHost.Settings;
        _motion.Changed += OnMotionChanged;
        _easeWatch.Add(this.GetResourceObservable("Bazaar.motion.duration.hover").Subscribe(new Watch(Ease)));
        _easeWatch.Add(this.GetResourceObservable("Bazaar.reducedMotion").Subscribe(new Watch(Ease)));
        Ease();
    }

    private void Detach()
    {
        if (_motion is not null) _motion.Changed -= OnMotionChanged;
        _motion = null;
        foreach (var watch in _easeWatch) watch.Dispose();
        _easeWatch.Clear();
    }

    private void OnMotionChanged(object? sender, EventArgs e) => Ease();

    // Hover feedback eases over the hover duration (doc 101 section 1.1: 80 ms, no travel); reduced motion changes the fill at once.
    private void Ease()
    {
        var reduced = (_motion ?? MotionHost.Settings).Effective == MotionLevel.Reduced || this.TryFindResource("Bazaar.reducedMotion", out var flag) && flag is true;
        if (reduced || !this.TryFindResource("Bazaar.motion.duration.hover", out var value) || value is not double ms || ms <= 0)
        {
            Transitions = null;
            return;
        }

        Transitions = [new BrushTransition { Property = BackgroundProperty, Duration = TimeSpan.FromMilliseconds(ms) }];
    }

    private sealed class Watch(Action changed) : IObserver<object?>
    {
        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }

        public void OnNext(object? value) => changed();
    }
}
