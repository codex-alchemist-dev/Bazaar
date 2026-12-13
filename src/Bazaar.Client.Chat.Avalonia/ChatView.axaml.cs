using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Bazaar.Client.Chat.Abstractions;
using Bazaar.Client.Chat.Avalonia;
using Bazaar.Client.Focus;
using Bazaar.Client.Focus.Avalonia;
using Bazaar.Client.Motion;
using Bazaar.Client.Motion.Avalonia;
using ISelectable = Bazaar.Client.Focus.ISelectable;

namespace Bazaar.Client.Chat;

/// <summary>
/// The group chat view (docs/design/100 section 4, Messages; doc 101 section 1.1): messages in author groups with date separators, and the
/// composer, a sunken well with the send and attach icon buttons. Its DataContext is an <see cref="IChatViewModel"/>. The message list is
/// keyboard-selectable through <see cref="Selection"/> (region <see cref="FocusRegion.Chat"/>); activating a message opens its actions.
/// </summary>
public sealed partial class ChatView : UserControl, ISelectableHost
{
    /// <summary>The longest gap between two messages of one author that still groups them (setting <c>client.gc.group_window_min</c>).</summary>
    public static readonly StyledProperty<TimeSpan> GroupWindowProperty =
        AvaloniaProperty.Register<ChatView, TimeSpan>(nameof(GroupWindow), ChatGrouping.DefaultWindow, coerce: (_, w) => w < TimeSpan.Zero ? TimeSpan.Zero : w);

    /// <summary>
    /// The reader's own display name; a mention of it takes the accent-subtle chip. When unset, the view takes it from a
    /// <see cref="ChatViewModel"/> DataContext.
    /// </summary>
    public static readonly StyledProperty<string?> ReaderNameProperty = AvaloniaProperty.Register<ChatView, string?>(nameof(ReaderName));

    /// <summary>The chat's name as the rail shows it, such as <c>#general</c> or a person's name, for the composer's placeholder.</summary>
    public static readonly StyledProperty<string?> ChatTitleProperty = AvaloniaProperty.Register<ChatView, string?>(nameof(ChatTitle));

    /// <summary>
    /// Draws attachments and the attach controls (docs/design/27, items 6 and 7). Set by the head through the optional attachments module;
    /// null shows no strips and no attach button.
    /// </summary>
    public static readonly StyledProperty<IChatAttachmentPresenter?> AttachmentPresenterProperty =
        AvaloniaProperty.Register<ChatView, IChatAttachmentPresenter?>(nameof(AttachmentPresenter));

    /// <summary>Optional command run with the clicked <see cref="ChatLine"/> as parameter, for a view that binds instead of subscribing.</summary>
    public static readonly StyledProperty<System.Windows.Input.ICommand?> AuthorSelectedCommandProperty =
        AvaloniaProperty.Register<ChatView, System.Windows.Input.ICommand?>(nameof(AuthorSelectedCommand));

    // A ListSelectable only watches this view's own list, so it lives and dies with the view and needs no disposal.
    private readonly ISelectable _selection;
    private Dictionary<long, ChatRowShape> _shapes = [];
    private TimeProvider _clock = TimeProvider.System;
    private MessageListMotion? _lineMotion;
    private ButtonMotion? _sendMotion;
    private ObservableCollection<ChatLine>? _watched;
    private ITimer? _midnight;

    public ChatView()
    {
        InitializeComponent();

        Lines.ItemContainerTheme = BareItemTheme();
        Lines.ItemTemplate = new FuncDataTemplate<ChatLine>((_, _) => new ChatMessageRow(this), supportsRecycling: true);
        _selection = new ListSelectable(Lines, OpenActions);
        MentionList.ItemTemplate = new FuncDataTemplate<MentionSuggestion>((_, _) => MentionRow(), supportsRecycling: true);
        StyleComposer();

        DataContextChanged += OnChatDataContextChanged;
        SendButton.Click += OnSendClick;
        DraftBox.AddHandler(KeyDownEvent, OnDraftKeyDown, RoutingStrategies.Tunnel);
        DraftBox.GotFocus += (_, _) => UpdateComposerFocus();
        DraftBox.LostFocus += (_, _) => UpdateComposerFocus();
        DraftBox.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty) UpdateSendIcon();
        };
        MentionList.AddHandler(InputElement.TappedEvent, OnMentionTapped);
        Lines.AddHandler(InputElement.TappedEvent, OnLinesTapped);
    }

    /// <summary>
    /// Raised when the person clicks an author's avatar in a row, or picks "Open profile" in a message's actions. The chat module only
    /// raises it; what answers it (a profile card) is composed in by the head, so Chat holds no profile feature code.
    /// </summary>
    public event EventHandler<AuthorSelectedEventArgs>? AuthorSelected;

    /// <summary>
    /// Raised when the person clicks a message's "edited" caption, or picks "Show versions" in its actions: the head answers it with the
    /// message's versions (the server's <c>gc/{gc}/messages/{id}/versions</c> route, <c>HttpMessageHistorySource</c>).
    /// </summary>
    public event EventHandler<MessageVersionsRequestedEventArgs>? VersionsRequested;

    /// <summary>
    /// The message list for keyboard selection, for region <see cref="FocusRegion.Chat"/>: <c>j</c>/<c>k</c> move the selected message,
    /// <c>Enter</c> opens its actions. The head registers it with its region map.
    /// </summary>
    public ISelectable Selection => _selection;

    /// <inheritdoc cref="GroupWindowProperty"/>
    public TimeSpan GroupWindow
    {
        get => GetValue(GroupWindowProperty);
        set => SetValue(GroupWindowProperty, value);
    }

    /// <inheritdoc cref="ChatTitleProperty"/>
    public string? ChatTitle
    {
        get => GetValue(ChatTitleProperty);
        set => SetValue(ChatTitleProperty, value);
    }

    /// <summary>Where "Today" and "Yesterday" are counted from. The system clock unless a test sets another.</summary>
    public TimeProvider Clock
    {
        get => _clock;
        set
        {
            _clock = value ?? throw new ArgumentNullException(nameof(value));
            Reshape();
        }
    }

    public IChatAttachmentPresenter? AttachmentPresenter
    {
        get => GetValue(AttachmentPresenterProperty);
        set => SetValue(AttachmentPresenterProperty, value);
    }

    public System.Windows.Input.ICommand? AuthorSelectedCommand
    {
        get => GetValue(AuthorSelectedCommandProperty);
        set => SetValue(AuthorSelectedCommandProperty, value);
    }

    /// <inheritdoc cref="ReaderNameProperty"/>
    public string? ReaderName
    {
        get => GetValue(ReaderNameProperty) ?? (DataContext as ChatViewModel)?.ReaderName;
        set => SetValue(ReaderNameProperty, value);
    }

    /// <summary>The composer's placeholder: "Message #general", or "Write a message" while the chat has no title.</summary>
    public string Placeholder => string.IsNullOrWhiteSpace(ChatTitle) ? "Write a message" : "Message " + ChatTitle;

    /// <summary>The open actions of the selected message, or null when none are open.</summary>
    internal MenuFlyout? ActionsFlyout { get; private set; }

    /// <summary>The send button's motion while the view is loaded, for tests.</summary>
    internal ButtonMotion? SendMotion => _sendMotion;

    /// <summary>The composer's well border colour token now, for tests.</summary>
    internal string WellBorderToken { get; private set; } = "color.border.subtle";

    /// <summary>Moves keyboard focus into the draft (insert mode, docs/design/100 section 3).</summary>
    public void FocusComposer()
    {
        DraftBox.Focus();
        DraftBox.CaretIndex = DraftBox.Text?.Length ?? 0;
    }

    /// <summary>The shape of <paramref name="line"/> among its neighbours: whether it opens a group and which date separator it draws.</summary>
    public ChatRowShape ShapeOf(ChatLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        return _shapes.TryGetValue(line.N, out var shape) ? shape : ChatRowShape.Lone;
    }

    internal void RequestVersions(ChatLine line, Control anchor) => VersionsRequested?.Invoke(this, new MessageVersionsRequestedEventArgs(line, anchor));

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == AttachmentPresenterProperty) ComposeAttachments();
        else if (change.Property == GroupWindowProperty) Reshape();
        else if (change.Property == ChatTitleProperty) DraftBox.PlaceholderText = Placeholder;
        else if (change.Property == ReaderNameProperty)
        {
            foreach (var row in Lines.GetVisualDescendants().OfType<ChatMessageRow>()) row.RefreshReader();
        }
    }

    // Motion lives while the view is in a window, so a long-lived motion state never keeps a closed view alive.
    // The send launch plays before the send clears the draft, so it still sees the text.
    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        _lineMotion ??= MessageListMotion.Attach(Lines, item => item is ChatLine { Own: true } ? DropletKind.OwnSent : DropletKind.Arrival);
        _sendMotion ??= ButtonMotion.AttachSend(SendButton, DraftBox);
        Reshape();
    }

    protected override void OnUnloaded(RoutedEventArgs e)
    {
        base.OnUnloaded(e);
        _lineMotion?.Dispose();
        _lineMotion = null;
        _sendMotion?.Dispose();
        _sendMotion = null;
        _midnight?.Dispose();
        _midnight = null;
    }

    // The list item keeps only a presenter: the row draws its own hover, selection and own-message fill, so a date separator above a
    // message is never filled with it and the group stroke runs on from row to row.
    private static ControlTheme BareItemTheme() => new(typeof(ListBoxItem))
    {
        Setters =
        {
            new Setter(TemplatedControl.TemplateProperty, new FuncControlTemplate<ListBoxItem>((item, _) => new ContentPresenter
            {
                Name = "PART_ContentPresenter",
                Background = ChatVisuals.Clear,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                [!ContentPresenter.ContentProperty] = item[!ContentControl.ContentProperty],
                [!ContentPresenter.ContentTemplateProperty] = item[!ContentControl.ContentTemplateProperty],
            })),
        },
    };

    // The composer: a sunken well with a subtle hairline that turns strong while the draft has focus, the draft without its own chrome,
    // the insert key hint while unfocused and the send icon button.
    private void StyleComposer()
    {
        ThemeBinding.BindBrush(ComposerWell, Border.BackgroundProperty, "color.surface.sunken");
        ThemeBinding.BindRadius(ComposerWell, "radius.sm");
        ThemeBinding.BindPadding(ComposerWell, "space.xs", "space.xs");
        ThemeBinding.BindLength(ComposerArea, "space.sm", x => ComposerArea.Spacing = x);
        ThemeBinding.BindLength(this, "space.lg", x =>
        {
            ComposerArea.Margin = new Thickness(x, x / 2, x, x);
            StatusLine.Margin = new Thickness(x, x / 2, x, 0);
        });
        ThemeBinding.BindRadius(MentionPopup, "radius.sm");
        ThemeBinding.BindPadding(MentionPopup, "space.xs", "space.xs");

        foreach (var key in new[]
        {
            "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused",
            "TextControlBorderBrush", "TextControlBorderBrushPointerOver", "TextControlBorderBrushFocused",
        })
        {
            DraftBox.Resources[key] = ChatVisuals.Clear;
        }

        DraftBox.BorderThickness = default;
        DraftBox.PlaceholderText = Placeholder;
        ChatVisuals.BindFamily(DraftBox, "font.family.ui");
        ThemeBinding.BindLength(DraftBox, "font.size.body", size => DraftBox.FontSize = size);

        InsertHint.Content = ThemeVisuals.KeyChip("i");
        ToolTip.SetTip(InsertHint, "Press i to write");
        ThemeBinding.BindLength(InsertHint, "space.sm", x => InsertHint.Margin = new Thickness(x, 0));

        SendIcon.Size = ThemeVisuals.BodySize + 2;
        ThemeBinding.BindLength(SendButton, "space.sm", x => SendButton.Padding = new Thickness(x));
        ThemeBinding.BindLength(SendButton, "radius.sm", r => SendButton.CornerRadius = new CornerRadius(r));
        ToolTip.SetTip(SendButton, "Send (Enter)");
        UpdateComposerFocus();
        UpdateSendIcon();
    }

    private void UpdateComposerFocus()
    {
        bool focused = DraftBox.IsFocused || DraftBox.IsKeyboardFocusWithin;
        WellBorderToken = focused ? "color.border.strong" : "color.border.subtle";
        ThemeBinding.BindBrush(ComposerWell, Border.BorderBrushProperty, WellBorderToken);
        InsertHint.IsVisible = !focused;
    }

    // The send icon is muted while there is nothing to send; with text the send motion fills the button with the accent, so the icon
    // takes the on-accent colour.
    private void UpdateSendIcon() =>
        ThemeBinding.BindBrush(SendIcon, Bazaar.Client.Icons.Avalonia.BazaarIcon.ForegroundProperty,
            string.IsNullOrWhiteSpace(DraftBox.Text) ? "color.text.muted" : "color.text.on.accent");

    private static Border MentionRow()
    {
        var name = new TextBlock { FontWeight = FontWeight.Medium, VerticalAlignment = VerticalAlignment.Center };
        name.Bind(TextBlock.TextProperty, new global::Avalonia.Data.Binding(nameof(MentionSuggestion.Name)));
        ThemeBinding.BindBrush(name, TextBlock.ForegroundProperty, "color.text.primary");
        var agent = ThemeVisuals.Caption("agent");
        agent.VerticalAlignment = VerticalAlignment.Center;
        agent.Bind(IsVisibleProperty, new global::Avalonia.Data.Binding(nameof(MentionSuggestion.IsAgent)));
        var line = new StackPanel { Orientation = Orientation.Horizontal, Children = { name, agent } };
        ThemeBinding.BindLength(line, "space.sm", x => line.Spacing = x);
        var row = new Border { Child = line, Background = ChatVisuals.Clear };
        row.Classes.Add("mention-row");
        ThemeBinding.BindRadius(row, "radius.sm");
        ThemeBinding.BindPadding(row, "space.sm", "space.xs");
        IDisposable? fill = null;
        void Follow()
        {
            fill?.Dispose();
            bool selected = row.DataContext is MentionSuggestion { IsSelected: true };
            row.Classes.Set("selected", selected);
            fill = selected ? row.Bind(Border.BackgroundProperty, row.GetResourceObservable("Bazaar.brush.color.state.selected")) : null;
            if (!selected) row.Background = ChatVisuals.Clear;
        }

        INotifyPropertyChanged? watched = null;
        row.DataContextChanged += (_, _) =>
        {
            if (watched is not null) watched.PropertyChanged -= OnPick;
            watched = row.DataContext as INotifyPropertyChanged;
            if (watched is not null) watched.PropertyChanged += OnPick;
            Follow();
        };
        return row;

        void OnPick(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MentionSuggestion.IsSelected)) Follow();
        }
    }

    // The attach button and the tray are bound to the chat's draft; the strips in rows that are already shown are drawn again.
    private void ComposeAttachments()
    {
        var presenter = AttachmentPresenter;
        var draft = DataContext as IChatAttachmentDraft;
        AttachButtonSlot.Content = Adopt(AttachButtonSlot, presenter is not null && draft is not null ? presenter.CreateAttachButton(draft) : null);
        AttachButtonSlot.IsVisible = AttachButtonSlot.Content is not null;
        PendingTraySlot.Content = Adopt(PendingTraySlot, presenter is not null && draft is not null ? presenter.CreatePendingTray(draft) : null);
        PendingTraySlot.IsVisible = PendingTraySlot.Content is not null;
        foreach (var slot in Lines.GetVisualDescendants().OfType<ChatAttachmentSlot>()) slot.Redraw(force: true);
    }

    // The presenter keeps one button and one tray per draft, so a second view of the same chat (the chat reopened from the rail, ngc1 or
    // topgc) gets controls an older view may still hold. A control has one parent: take it from the older slot first.
    private static Control? Adopt(ContentControl slot, Control? control)
    {
        if (control?.Parent is ContentControl older && !ReferenceEquals(older, slot))
        {
            older.Content = null;
        }

        return control;
    }

    private void OnLinesTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is not Visual source) return;
        var avatar = source as ChatAvatar ?? source.FindAncestorOfType<ChatAvatar>();
        if (avatar?.DataContext is not ChatLine line) return;
        e.Handled = true;
        SelectAuthor(line, avatar);
    }

    private void SelectAuthor(ChatLine line, Control anchor)
    {
        AuthorSelected?.Invoke(this, new AuthorSelectedEventArgs(line, anchor));
        if (AuthorSelectedCommand is { } command && command.CanExecute(line)) command.Execute(line);
    }

    // Enter on a selected message: its actions in a menu at the message. Copy the text, open the author's profile, and show the
    // versions of an edited message.
    private void OpenActions(int index)
    {
        if (index < 0 || index >= Lines.ItemCount || Lines.Items[index] is not ChatLine line) return;
        Control anchor = Lines.ContainerFromIndex(index) ?? Lines;
        var flyout = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        flyout.Items.Add(Action("Copy text", () => _ = CopyAsync(line.Text)));
        flyout.Items.Add(Action("Open profile", () => SelectAuthor(line, anchor)));
        if (line.Edited) flyout.Items.Add(Action("Show versions", () => RequestVersions(line, anchor)));
        flyout.Closed += (_, _) =>
        {
            if (ReferenceEquals(ActionsFlyout, flyout)) ActionsFlyout = null;
        };
        ActionsFlyout = flyout;
        flyout.ShowAt(anchor);
    }

    private static MenuItem Action(string header, Action run)
    {
        var item = new MenuItem { Header = header };
        AutomationProperties.SetName(item, header);
        item.Click += (_, _) => run();
        return item;
    }

    private async Task CopyAsync(string text)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard) await clipboard.SetTextAsync(text);
    }

    // The list shows the newest message: when lines are added the view scrolls to the last one, so a long chat never cuts the latest off.
    private void OnChatDataContextChanged(object? sender, EventArgs e)
    {
        if (_watched is not null) _watched.CollectionChanged -= OnLinesChanged;
        _watched = (DataContext as IChatViewModel)?.Lines;
        if (_watched is not null) _watched.CollectionChanged += OnLinesChanged;
        Reshape();
        ComposeAttachments();
        ScrollToNewest();
    }

    private void OnLinesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        Reshape();
        ScrollToNewest();
    }

    // Groups and separators depend on the neighbours, so every change shapes the whole list again and the rows on screen follow.
    private void Reshape()
    {
        var lines = _watched is { } watched ? watched.ToList() : [];
        var shapes = ChatGrouping.Shape(lines, _clock.GetUtcNow(), GroupWindow);
        var map = new Dictionary<long, ChatRowShape>(lines.Count);
        for (int i = 0; i < lines.Count; i++) map[lines[i].N] = shapes[i];
        _shapes = map;
        foreach (var row in Lines.GetVisualDescendants().OfType<ChatMessageRow>())
        {
            if (row.Line is { } line) row.SetShape(ShapeOf(line));
        }

        ScheduleMidnight();
    }

    // "Today" becomes "Yesterday" at the reader's midnight, so a chat left open overnight shapes itself again then. Only while loaded.
    private void ScheduleMidnight()
    {
        _midnight?.Dispose();
        _midnight = null;
        if (!IsLoaded) return;
        var now = _clock.GetLocalNow();
        var due = now.Date.AddDays(1) - now.DateTime;
        _midnight = _clock.CreateTimer(_ => Dispatcher.UIThread.Post(Reshape), null, due, Timeout.InfiniteTimeSpan);
    }

    private void ScrollToNewest() =>
        Dispatcher.UIThread.Post(() =>
        {
            if (Lines.ItemCount > 0) Lines.ScrollIntoView(Lines.ItemCount - 1);
        }, DispatcherPriority.Background);

    private async void OnSendClick(object? sender, RoutedEventArgs e)
    {
        _sendMotion?.LaunchIfArmed();
        await SendDraftAsync();
    }

    private void OnMentionTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is not ChatViewModel vm) return;
        if ((e.Source as Visual)?.DataContext is not MentionSuggestion pick) return;
        e.Handled = vm.AcceptMention(pick);
        DraftBox.Focus();
        DraftBox.CaretIndex = DraftBox.Text?.Length ?? 0;
    }

    private async void OnDraftKeyDown(object? sender, KeyEventArgs e)
    {
        // While names are offered, Tab or Enter takes the highlighted one, the arrows move it and Escape closes the list.
        if (DataContext is ChatViewModel { HasMentionSuggestions: true } mentions)
        {
            switch (e.Key)
            {
                case Key.Tab or Key.Enter when !e.KeyModifiers.HasFlag(KeyModifiers.Shift):
                    e.Handled = mentions.AcceptMention();
                    DraftBox.CaretIndex = DraftBox.Text?.Length ?? 0;
                    return;
                case Key.Down:
                    mentions.MoveMentionSelection(1);
                    e.Handled = true;
                    return;
                case Key.Up:
                    mentions.MoveMentionSelection(-1);
                    e.Handled = true;
                    return;
                case Key.Escape:
                    mentions.DismissMentions();
                    e.Handled = true;
                    return;
            }
        }

        if (e.Key != Key.Enter || e.KeyModifiers.HasFlag(KeyModifiers.Shift)) return;
        e.Handled = true;
        _sendMotion?.LaunchIfArmed();
        await SendDraftAsync();
    }

    private async Task SendDraftAsync()
    {
        if (DataContext is IChatViewModel vm) await vm.SendDraftAsync();
    }
}
