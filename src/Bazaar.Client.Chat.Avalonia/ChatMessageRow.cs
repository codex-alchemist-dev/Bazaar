using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Bazaar.Client.Abstractions;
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
/// <item>The reader's own messages sit in a raised bubble in a tinted surface, and others' on the plain surface (doc 100 section 4,
/// Messages): the bubble is the raised level (<c>color.surface.raised</c> with a <c>color.border.default</c> hairline and the card radius,
/// doc 100 elevation), a neutral tonal step, since doc 101 section 1.1 keeps the accent for the person's focus, selection and primary
/// action. The text, its mention chips and the attachment cards are inside the bubble; reactions sit under it.</item>
/// </list>
/// Hover fills the message with <c>color.state.hover</c>; selection (j/k, or a click) fills it with <c>color.state.selected</c> and shows
/// the 2 px accent bar on its left edge. The row reads hover and selection from its list item, whose own chrome the view removes. In the
/// phone shell (<see cref="ThemeVisuals.IsPhoneProperty"/>) there is no hover, and the text reads the phone type tokens (<see cref="ChatType"/>).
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
    private readonly ChatTouchTarget _avatarTarget;
    private readonly TextBlock _hoverTime;
    private readonly WrapPanel _header;
    private readonly ChatMessageText _body;
    private readonly ChatAttachmentSlot _attachments;
    private readonly StackPanel _bubbleContent;
    private readonly Border _bubble;
    private readonly ReactionStrip _reactions;
    private readonly StackPanel _content;
    private IDisposable? _fill;
    private IDisposable? _bubbleFill;
    private IDisposable? _bubbleBorder;
    private double _bubblePadX;
    private double _bubblePadY;
    private double _bubbleRadius;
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

        _dayLabel = ChatVisuals.Caption(string.Empty);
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
        // The avatar is drawn at 32 px; its tap target grows to 48 dp on the phone without moving anything (doc 101 section 6.1 Targets).
        _avatarTarget = new ChatTouchTarget(_avatar);
        _hoverTime = ChatVisuals.Caption(string.Empty);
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
        _bubbleContent = new StackPanel { Children = { _body, _attachments } };
        _bubble = new Border { Child = _bubbleContent, HorizontalAlignment = HorizontalAlignment.Left };
        _content = new StackPanel { Children = { _header, _bubble, _reactions } };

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
        ThemeBinding.BindLength(this, "space.md", x => { _bubblePadX = x; RefreshBubble(); });
        ThemeBinding.BindLength(this, "space.sm", x => { _bubblePadY = x; RefreshBubble(); });
        ThemeBinding.BindLength(this, "radius.md", r => { _bubbleRadius = r; RefreshBubble(); });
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

    /// <summary>The surface token of the message's bubble: <c>color.surface.raised</c> for the reader's own message, null for others' (plain surface).</summary>
    public string? BubbleToken { get; private set; }

    /// <summary>The bubble around the text and attachments, for tests.</summary>
    internal Border Bubble => _bubble;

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

    /// <summary>The avatar's tap target: the avatar's own size on the desktop, at least 48 dp square on the phone.</summary>
    public ChatTouchTarget AvatarTarget => _avatarTarget;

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
        if (_container is not null)
        {
            _container.PropertyChanged -= OnContainerChanged;
            _container.ClearValue(ZIndexProperty);
            _container.ClearValue(ClipToBoundsProperty);
        }

        _container = null;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ThemeVisuals.IsPhoneProperty) Refresh();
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
        // The member's one hue, the same as on their board cards and their rail avatar (doc 101 section 1.1).
        int hue = MemberHue.IndexOf(line.AuthorId);
        _avatar.Hue = hue;
        _avatar.IsAgent = agent;
        _hoverTime.Text = line.Time;
        StrokeToken = ThemeVisuals.HueToken(hue);
        ThemeBinding.BindBrush(_stroke, BackgroundProperty, StrokeToken);

        var author = new TextBlock { Text = name, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        ChatVisuals.BindFamily(author, "font.family.ui");
        ChatType.Size(author, ChatTypeRole.Body);
        ThemeBinding.BindBrush(author, TextBlock.ForegroundProperty, "color.text.primary");
        _header.Children.Add(author);
        if (line.HasPresence) _header.Children.Add(new ChatPresenceDot { Label = line.Presence, Hue = line.PresenceHue });
        // No role, no badge: the rounded-square avatar already marks an agent (doc 101 section 1.1).
        if (line.HasRole) _header.Children.Add(new ChatRoleBadge { Text = line.Role });
        if (line.HasModel) _header.Children.Add(new ChatRoleBadge { Text = line.Model });
        var time = ChatVisuals.Caption(line.Time);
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
        ApplyBubble(line.Own);
    }

    // The reader's own message: a raised bubble (the raised surface, a hairline one step from the border, the card radius, inner padding).
    // Others': the plain surface, no chrome, so the text lines up under the name.
    private void ApplyBubble(bool own)
    {
        string? token = own ? "color.surface.raised" : null;
        if (token == BubbleToken) return;
        BubbleToken = token;
        _bubbleFill?.Dispose();
        _bubbleBorder?.Dispose();
        _bubbleFill = _bubbleBorder = null;
        if (token is null)
        {
            _bubble.Background = null;
            _bubble.BorderBrush = null;
            _bubble.BorderThickness = default;
            _bubble.Padding = default;
            _bubble.CornerRadius = default;
            return;
        }

        _bubbleFill = _bubble.Bind(BackgroundProperty, _bubble.GetResourceObservable("Bazaar.brush." + token));
        _bubbleBorder = _bubble.Bind(BorderBrushProperty, _bubble.GetResourceObservable("Bazaar.brush.color.border.default"));
        _bubble.BorderThickness = new Thickness(1);
        _bubble.Padding = new Thickness(_bubblePadX, _bubblePadY);
        _bubble.CornerRadius = new CornerRadius(_bubbleRadius);
    }

    private void RefreshBubble()
    {
        if (BubbleToken is null) return;
        _bubble.Padding = new Thickness(_bubblePadX, _bubblePadY);
        _bubble.CornerRadius = new CornerRadius(_bubbleRadius);
    }

    /// <summary>The view's reader name changed: mention chips are drawn again.</summary>
    internal void RefreshReader() => _body.ReaderName = _owner?.ReaderName;

    // The header, separator and spacing follow the shape: a group opens with a gap above it, and its rows touch so the stroke runs on.
    private void ApplyShape()
    {
        bool starts = _shape.StartsGroup;
        _header.IsVisible = starts;
        _gutter.Child = starts ? _avatarTarget : _hoverTime;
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

    // On the phone the "edited" caption's 48 dp target can spill past the row onto the next message (doc 101 section 6.1 Targets). The
    // list item clips, and the next message is drawn later and would take the touch there, so an edited row's item stops clipping and is
    // lifted over its neighbours. The spill is clear, so neither changes anything drawn; on the desktop nothing spills and both are left
    // alone.
    private void Stack()
    {
        if (_container is null) return;
        if (ThemeVisuals.GetIsPhone(this) && _line?.Edited == true)
        {
            _container.ZIndex = 1;
            _container.ClipToBounds = false;
        }
        else
        {
            _container.ClearValue(ZIndexProperty);
            _container.ClearValue(ClipToBoundsProperty);
        }
    }

    // Selection beats hover; at rest the row is clear (the reader's own message carries its bubble instead). A phone has no hover: a
    // touch leaves the pointer "over" the row, so a hover fill would stay lit after a tap (doc 93 "Desktop and phone split").
    private void Refresh()
    {
        Stack();
        bool selected = _container?.IsSelected == true;
        bool hover = !ThemeVisuals.GetIsPhone(this) && _container?.IsPointerOver == true;
        _bar.IsVisible = selected;
        _hoverTime.Opacity = !_shape.StartsGroup && (selected || hover) ? 1 : 0;
        string? token = selected ? "color.state.selected" : hover ? "color.state.hover" : null;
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
