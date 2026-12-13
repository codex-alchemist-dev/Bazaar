using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Bazaar.Client.Chat.Abstractions;
using Bazaar.Client.Motion.Avalonia;

namespace Bazaar.Client.Chat;

/// <summary>
/// One message in the chat list (docs/design/100 section 4, Messages; doc 101 section 1.1). Its <see cref="ChatRowShape"/> decides how
/// it sits among its neighbours:
/// <list type="bullet">
/// <item>A row that opens an author group shows the header once: the avatar with the member's hue ring, the name in primary text, the
/// role and model badges as quiet outline pills, the time as a caption and the cost in muted mono.</item>
/// <item>A row that continues a group has no header; its time shows in the avatar column on hover or selection.</item>
/// <item>A 2 px stroke in the member's hue runs down the left of the whole group (colour belongs to people).</item>
/// <item>A new day draws a centred caption between hairlines above the row.</item>
/// <item>The reader's own messages keep the same layout on a faint raised fill, not a bubble.</item>
/// </list>
/// Hover fills the message with <c>color.state.hover</c>; selection (j/k, or a click) fills it with <c>color.state.selected</c> and shows
/// the 2 px accent bar on its left edge. The row reads hover and selection from its list item, whose own chrome the view removes.
/// </summary>
public sealed class ChatMessageRow : Border
{
    private readonly ChatView? _owner;
    private readonly Grid _separator;
    private readonly TextBlock _dayLabel;
    private readonly Border _message;
    private readonly Border _bar;
    private readonly Border _stroke;
    private readonly Border _gutter;
    private readonly ChatAvatar _avatar;
    private readonly TextBlock _hoverTime;
    private readonly WrapPanel _header;
    private readonly ChatMessageText _body;
    private readonly ChatAttachmentSlot _attachments;
    private readonly ReactionStrip _reactions;
    private readonly StackPanel _content;
    private IDisposable? _fill;
    private ListBoxItem? _container;
    private ChatLine? _line;
    private ChatRowShape _shape = ChatRowShape.Lone;
    private double _groupGap;
    private double _lineGap;
    private double _gutterLeft;

    /// <summary>Builds an empty row; it fills itself from its <see cref="StyledElement.DataContext"/>, a <see cref="ChatLine"/>.</summary>
    /// <param name="owner">The chat view that holds the row, for its shapes, the reader's name and the versions event; null in isolation.</param>
    public ChatMessageRow(ChatView? owner = null)
    {
        _owner = owner;

        _dayLabel = ThemeVisuals.Caption(string.Empty);
        _dayLabel.TextWrapping = TextWrapping.NoWrap;
        _dayLabel.VerticalAlignment = VerticalAlignment.Center;
        _separator = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,*"), IsVisible = false };
        var left = ChatVisuals.Hairline();
        var right = ChatVisuals.Hairline();
        Grid.SetColumn(_dayLabel, 1);
        Grid.SetColumn(right, 2);
        _separator.Children.Add(left);
        _separator.Children.Add(_dayLabel);
        _separator.Children.Add(right);
        ThemeBinding.BindLength(_separator, "space.md", x => _separator.ColumnSpacing = x);
        ThemeBinding.BindLength(_separator, "space.lg", x => _separator.Margin = new Thickness(x, x, x, x / 2));

        _stroke = new Border { Width = ThemeVisuals.StrokeWidth, HorizontalAlignment = HorizontalAlignment.Left, IsHitTestVisible = false };
        _avatar = new ChatAvatar();
        _hoverTime = ThemeVisuals.Caption(string.Empty);
        _hoverTime.TextWrapping = TextWrapping.NoWrap;
        _hoverTime.HorizontalAlignment = HorizontalAlignment.Center;
        _hoverTime.VerticalAlignment = VerticalAlignment.Top;
        _hoverTime.Opacity = 0;
        _gutter = new Border { Width = ChatAvatar.AvatarSize, VerticalAlignment = VerticalAlignment.Top };

        _header = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        ThemeBinding.BindLength(_header, "space.sm", x => { _header.ItemSpacing = x; _header.LineSpacing = x / 4; });
        _body = new ChatMessageText();
        _body.EditedTapped += (_, marker) =>
        {
            if (_line is not null) _owner?.RequestVersions(_line, marker);
        };
        _attachments = new ChatAttachmentSlot { IsVisible = false };
        _reactions = new ReactionStrip { IsVisible = false };
        _reactions.Children.CollectionChanged += (_, _) => _reactions.IsVisible = _reactions.Children.Count > 0;
        _content = new StackPanel { Children = { _header, _body, _attachments, _reactions } };

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*") };
        Grid.SetColumn(_gutter, 1);
        Grid.SetColumn(_content, 2);
        grid.Children.Add(_stroke);
        grid.Children.Add(_gutter);
        grid.Children.Add(_content);

        var inner = new Border { Child = grid };
        ThemeBinding.BindLength(inner, "space.sm", x => inner.Padding = new Thickness(x, 0, x * 2, 0));
        _bar = new Border { Width = ThemeVisuals.StrokeWidth, HorizontalAlignment = HorizontalAlignment.Left, IsVisible = false, IsHitTestVisible = false };
        ThemeBinding.BindBrush(_bar, BackgroundProperty, "color.accent.default");
        _message = new Border { Child = new Panel { Children = { inner, _bar } }, Background = ChatVisuals.Clear };

        ThemeBinding.BindLength(this, "space.sm", x => { _gutterLeft = x; ApplyShape(); });
        ThemeBinding.BindLength(this, "space.md", x => { _groupGap = x; ApplyShape(); });
        ThemeBinding.BindLength(this, "space.xs", x => { _lineGap = x / 2; ApplyShape(); });
        ThemeBinding.BindBrush(_hoverTime, TextBlock.ForegroundProperty, "color.text.muted");
        Child = new StackPanel { Children = { _separator, _message } };
    }

    /// <summary>The line the row shows, or null before it has one.</summary>
    public ChatLine? Line => _line;

    /// <summary>How the row sits among its neighbours now.</summary>
    public ChatRowShape Shape => _shape;

    /// <summary>True while the row shows the group header (avatar, name, badges, time).</summary>
    public bool ShowsHeader => _header.IsVisible;

    /// <summary>The hue token of the group stroke, for tests.</summary>
    public string? StrokeToken { get; private set; }

    /// <summary>The group stroke, for tests.</summary>
    internal Border StrokeBorder => _stroke;

    /// <summary>The colour token the message is filled with now, or null when it is clear (for tests).</summary>
    public string? FillToken { get; private set; }

    /// <summary>True while the accent selection bar shows.</summary>
    public bool ShowsSelectionBar => _bar.IsVisible;

    /// <summary>The date separator's words, or null when the row draws none.</summary>
    public string? DayLabel => _separator.IsVisible ? _dayLabel.Text : null;

    /// <summary>The message body.</summary>
    public ChatMessageText Body => _body;

    /// <summary>The time in the avatar column of a continuing row; it shows on hover and selection.</summary>
    public TextBlock HoverTime => _hoverTime;

    /// <summary>The avatar of a row that opens a group.</summary>
    public ChatAvatar Avatar => _avatar;

    /// <summary>Applies a new shape (the view calls this when the lines around the row change).</summary>
    public void SetShape(ChatRowShape shape)
    {
        ArgumentNullException.ThrowIfNull(shape);
        if (shape == _shape) return;
        _shape = shape;
        ApplyShape();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        _line = DataContext as ChatLine;
        Fill();
        _shape = _line is not null && _owner is not null ? _owner.ShapeOf(_line) : ChatRowShape.Lone;
        ApplyShape();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _container = this.FindAncestorOfType<ListBoxItem>();
        if (_container is not null) _container.PropertyChanged += OnContainerChanged;
        Refresh();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_container is not null) _container.PropertyChanged -= OnContainerChanged;
        _container = null;
    }

    private void OnContainerChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == ListBoxItem.IsSelectedProperty || e.Property == IsPointerOverProperty) Refresh();
    }

    // Everything that depends on the line alone: the header's pieces, the body, attachments and reactions, the hue.
    private void Fill()
    {
        _header.Children.Clear();
        if (_line is not { } line)
        {
            _body.Body = null;
            return;
        }

        bool agent = ChatAuthorLabels.IsAgent(line.Author);
        string name = ChatAuthorLabels.StripMarker(line.Author) ?? string.Empty;
        _avatar.DisplayName = name;
        _avatar.Hue = line.AvatarHue;
        _avatar.IsAgent = agent;
        _hoverTime.Text = line.Time;
        StrokeToken = ThemeVisuals.HueToken(line.AvatarHue);
        ThemeBinding.BindBrush(_stroke, BackgroundProperty, StrokeToken);

        var author = new TextBlock { Text = name, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, FontSize = ThemeVisuals.BodySize };
        ChatVisuals.BindFamily(author, "font.family.ui");
        ThemeBinding.BindLength(author, "font.size.body", size => author.FontSize = size);
        ThemeBinding.BindBrush(author, TextBlock.ForegroundProperty, "color.text.primary");
        _header.Children.Add(author);
        if (line.HasPresence) _header.Children.Add(new ChatPresenceDot { Label = line.Presence, Hue = line.PresenceHue });
        if (line.HasRole) _header.Children.Add(new ChatRoleBadge { Text = line.Role });
        else if (agent) _header.Children.Add(new ChatRoleBadge { Text = "agent" });
        if (line.HasModel) _header.Children.Add(new ChatRoleBadge { Text = line.Model });
        var time = ThemeVisuals.Caption(line.Time);
        time.VerticalAlignment = VerticalAlignment.Center;
        _header.Children.Add(time);
        if (line.HasCost) _header.Children.Add(ChatVisuals.MutedMono(line.Cost!));

        _body.ReaderName = _owner?.ReaderName;
        _body.Edited = line.Edited;
        _body.Segments = line.Segments;
        _body.Body = line.Text;
        _body.IsVisible = !string.IsNullOrEmpty(line.Text) || line.Edited;
        _attachments.Line = line;
        _reactions.Reactions = line.Reactions;
        _reactions.IsVisible = _reactions.Children.Count > 0;
    }

    /// <summary>The view's reader name changed: mention chips are drawn again.</summary>
    internal void RefreshReader() => _body.ReaderName = _owner?.ReaderName;

    // The header, separator and spacing follow the shape: a group opens with a gap above it, and its rows touch so the stroke runs on.
    private void ApplyShape()
    {
        bool starts = _shape.StartsGroup;
        _header.IsVisible = starts;
        _gutter.Child = starts ? _avatar : _hoverTime;
        _separator.IsVisible = _shape.DayLabel is not null;
        _dayLabel.Text = _shape.DayLabel;
        _message.Margin = new Thickness(0, starts && _shape.DayLabel is null ? _groupGap : 0, 0, 0);
        double top = starts ? _lineGap * 2 : _lineGap;
        _gutter.Margin = new Thickness(_gutterLeft, 0, 0, 0);
        _content.Margin = new Thickness(_groupGap, top, 0, _lineGap);
        _gutter.Padding = new Thickness(0, starts ? top : top + 2, 0, 0);
        _header.Margin = new Thickness(0, 0, 0, _lineGap);
        _attachments.Margin = new Thickness(0, _lineGap * 2, 0, 0);
        _reactions.Margin = new Thickness(0, _lineGap * 2, 0, 0);
        Refresh();
    }

    // Selection beats hover beats the reader's own fill.
    private void Refresh()
    {
        bool selected = _container?.IsSelected == true;
        bool hover = _container?.IsPointerOver == true;
        _bar.IsVisible = selected;
        _hoverTime.Opacity = !_shape.StartsGroup && (selected || hover) ? 1 : 0;
        string? token = selected ? "color.state.selected" : hover ? "color.state.hover" : _line?.Own == true ? "color.surface.raised" : null;
        if (token == FillToken) return;
        FillToken = token;
        _fill?.Dispose();
        _fill = null;
        if (token is null)
        {
            _message.Background = ChatVisuals.Clear;
            return;
        }

        _fill = _message.Bind(BackgroundProperty, _message.GetResourceObservable("Bazaar.brush." + token));
    }
}
