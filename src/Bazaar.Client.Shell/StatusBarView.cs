using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Bazaar.Client.Motion.Avalonia;

namespace Bazaar.Client.Shell;

/// <summary>
/// The status bar along the bottom of the desktop shell (doc 100 section 2), drawn from a <see cref="StatusBarModel"/> and kept in step
/// with it. Left: the mode chip ("Normal", "Insert", "Command", "Palette"; Insert and Command on the accent selection fill), the pending
/// keys in mono, the overlay expansion and any notice. Right: the key hints as key chips with plain labels, the active region's name and
/// the connection chip (a state dot and its words). It is <c>layout.statusbar.height</c> tall on the sunken surface with a subtle top
/// hairline; every colour, size and gap is a theme token, so a theme switch restyles it live.
/// </summary>
public sealed class StatusBarView : Border
{
    /// <summary>The <see cref="Control.Name"/> of the mode chip's text.</summary>
    public const string ModeName = "status-mode";

    /// <summary>The <see cref="Control.Name"/> of the pending keys.</summary>
    public const string PendingName = "status-pending";

    /// <summary>The <see cref="Control.Name"/> of the overlay expansion.</summary>
    public const string OverlayName = "status-overlay";

    /// <summary>The <see cref="Control.Name"/> of the notice.</summary>
    public const string NoticeName = "status-notice";

    /// <summary>The <see cref="Control.Name"/> of the active region's name.</summary>
    public const string RegionName = "status-region";

    /// <summary>The <see cref="Control.Name"/> of the connection chip's text.</summary>
    public const string ConnectionName = "status-connection";

    /// <summary>The <see cref="Control.Name"/> of the panel holding the key hints.</summary>
    public const string HintsName = "status-hints";

    private readonly StatusBarModel _model;
    private readonly Border _modeChip;
    private readonly TextBlock _mode;
    private readonly TextBlock _pending;
    private readonly TextBlock _overlay;
    private readonly TextBlock _notice;
    private readonly StackPanel _hints = new() { Name = HintsName, Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _region;
    private readonly Ellipse _dot = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _connection;
    private bool _subscribed;

    public StatusBarView(StatusBarModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        _model = model;
        AutomationProperties.SetName(this, "Status bar");
        BorderThickness = new Thickness(0, 1, 0, 0);
        ThemeBinding.BindBrush(this, BackgroundProperty, "color.surface.sunken");
        ThemeBinding.BindBrush(this, BorderBrushProperty, "color.border.subtle");
        ThemeBinding.BindLength(this, "layout.statusbar.height", height => Height = height);
        ThemeBinding.BindLength(this, "space.md", pad => Padding = new Thickness(pad, 0));

        _mode = Text(ModeName, "color.text.primary", "Bazaar.font.size.label");
        _mode.FontWeight = FontWeight.SemiBold;
        _modeChip = new Border { Child = _mode, VerticalAlignment = VerticalAlignment.Center };
        ThemeBinding.BindRadius(_modeChip, "radius.sm");
        Chip(_modeChip, "space.sm");
        _pending = Mono(Text(PendingName, "color.text.primary", "Bazaar.font.size.mono"));
        _overlay = Text(OverlayName, "color.text.secondary", "Bazaar.font.size.label");
        _notice = Text(NoticeName, "color.text.primary", "Bazaar.font.size.label");
        _region = Text(RegionName, "color.text.secondary", "Bazaar.font.size.label");
        _connection = Text(ConnectionName, "color.text.secondary", "Bazaar.font.size.label");
        ThemeBinding.BindLength(_dot, "space.sm", size =>
        {
            _dot.Width = size;
            _dot.Height = size;
        });
        ThemeBinding.BindLength(_hints, "space.md", gap => _hints.Spacing = gap);

        var connectionChip = Row("space.xs", _dot, _connection);
        AutomationProperties.SetName(connectionChip, "Connection");
        var left = Row("space.md", _modeChip, _pending, _overlay, _notice);
        var right = Row("space.lg", _hints, _region, connectionChip);
        right.HorizontalAlignment = HorizontalAlignment.Right;
        // The left side gives way first: a long overlay trims before it reaches the hints.
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { left, right } };
        Grid.SetColumn(right, 1);
        _overlay.TextTrimming = TextTrimming.CharacterEllipsis;
        _notice.TextTrimming = TextTrimming.CharacterEllipsis;
        Child = grid;

        ApplyAll();
        _model.PropertyChanged += OnModelChanged;
        _subscribed = true;
    }

    // The model usually outlives a view (the head keeps it), so the view lets go of it while it is out of the tree and catches up when back.
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (!_subscribed)
        {
            _model.PropertyChanged += OnModelChanged;
            _subscribed = true;
            ApplyAll();
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _model.PropertyChanged -= OnModelChanged;
        _subscribed = false;
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        // The key layer writes from the UI thread; a connection change may come from a socket thread.
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => Apply(e.PropertyName));
            return;
        }

        Apply(e.PropertyName);
    }

    private void ApplyAll() => Apply(null);

    private void Apply(string? property)
    {
        bool all = property is null;
        if (all || property == nameof(StatusBarModel.Mode))
        {
            _mode.Text = _model.Mode;
            // Typing modes take the accent selection fill, so the person sees at a glance that keys now go into text (doc 100 section 2).
            bool typing = _model.Mode is "Insert" or "Command";
            ThemeBinding.BindBrush(_modeChip, BackgroundProperty, typing ? "color.accent.subtle" : "color.surface.raised");
        }

        if (all || property == nameof(StatusBarModel.Pending))
        {
            Show(_pending, _model.Pending);
        }

        if (all || property == nameof(StatusBarModel.Overlay))
        {
            Show(_overlay, _model.Overlay);
        }

        if (all || property == nameof(StatusBarModel.Notice))
        {
            Show(_notice, _model.Notice);
        }

        if (all || property == nameof(StatusBarModel.Hints))
        {
            RebuildHints();
        }

        if (all || property == nameof(StatusBarModel.Region))
        {
            Show(_region, _model.Region);
        }

        if (all || property is nameof(StatusBarModel.Connection) or nameof(StatusBarModel.ConnectionLabel) or nameof(StatusBarModel.CacheAge))
        {
            _connection.Text = _model.ConnectionLabel;
            ThemeBinding.BindBrush(_dot, Shape.FillProperty, DotToken(_model.Connection));
        }
    }

    // Live is the healthy colour; offline warns, an update the server requires is the failing colour; connecting stays neutral.
    private static string DotToken(ConnectionState state) => state switch
    {
        ConnectionState.Live => "color.health.healthy.background",
        ConnectionState.Offline => "color.health.degraded.background",
        ConnectionState.UpdateRequired => "color.health.failing.background",
        _ => "color.text.muted",
    };

    private void RebuildHints()
    {
        _hints.Children.Clear();
        foreach (KeyHint hint in _model.Hints)
        {
            var chip = new Border { Child = Mono(Text(null, "color.text.secondary", "Bazaar.font.size.caption", hint.Keys)), VerticalAlignment = VerticalAlignment.Center, BorderThickness = new Thickness(1) };
            ThemeBinding.BindBrush(chip, BackgroundProperty, "color.surface.raised");
            ThemeBinding.BindBrush(chip, BorderBrushProperty, "color.border.default");
            ThemeBinding.BindRadius(chip, "radius.sm");
            Chip(chip, "space.xs");
            var row = Row("space.xs", chip, Text(null, "color.text.muted", "Bazaar.font.size.label", hint.Label));
            AutomationProperties.SetName(row, hint.Keys + " " + hint.Label);
            _hints.Children.Add(row);
        }
    }

    // A chip's padding: the given step sideways and half the smallest step up and down, so the text sits clear of the edge and the
    // chip stays well inside the 28 px bar.
    private static void Chip(Border chip, string sideToken)
    {
        double side = 0, top = 0;
        void Apply() => chip.Padding = new Thickness(side, top);
        ThemeBinding.BindLength(chip, sideToken, x => { side = x; Apply(); });
        ThemeBinding.BindLength(chip, "space.xs", x => { top = x / 2; Apply(); });
    }

    private static void Show(TextBlock block, string text)
    {
        block.Text = text;
        block.IsVisible = text.Length > 0;
    }

    private static TextBlock Text(string? name, string colourToken, string sizeKey, string? text = null)
    {
        var block = new TextBlock { Name = name, Text = text, VerticalAlignment = VerticalAlignment.Center };
        ThemeBinding.BindBrush(block, TextBlock.ForegroundProperty, colourToken);
        block.Bind(TextBlock.FontSizeProperty, block.GetResourceObservable(sizeKey));
        return block;
    }

    // Key sequences are machine values, so they take the mono face (doc 101 section 1.1).
    private static TextBlock Mono(TextBlock block)
    {
        block.Bind(TextBlock.FontFamilyProperty, block.GetResourceObservable("Bazaar.font.family.mono"));
        return block;
    }

    private static StackPanel Row(string gapToken, params Control[] children)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        ThemeBinding.BindLength(row, gapToken, gap => row.Spacing = gap);
        foreach (Control child in children)
        {
            row.Children.Add(child);
        }

        return row;
    }
}
