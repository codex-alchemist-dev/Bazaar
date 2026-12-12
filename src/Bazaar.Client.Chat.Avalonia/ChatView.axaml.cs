using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Bazaar.Client.Chat.Abstractions;
using Bazaar.Client.Chat.Avalonia;
using Bazaar.Client.Motion;
using Bazaar.Client.Motion.Avalonia;

namespace Bazaar.Client.Chat;

/// <summary>The group chat view: lines, a draft box and a send button. Its DataContext is an <see cref="IChatViewModel"/>.</summary>
public sealed partial class ChatView : UserControl
{
    public ChatView()
    {
        InitializeComponent();

        // The send button is the view's one primary action; the draft box shares the control radius (doc 93, tokens only).
        ThemeVisuals.Primary(SendButton);
        ThemeVisuals.Input(DraftBox);
        ThemeBinding.BindRadius(MentionPopup, "radius.sm");
        DataContextChanged += OnChatDataContextChanged;
        SendButton.Click += OnSendClick;
        DraftBox.AddHandler(KeyDownEvent, OnDraftKeyDown, RoutingStrategies.Tunnel);
        MentionList.AddHandler(InputElement.TappedEvent, OnMentionTapped);
        Lines.AddHandler(InputElement.TappedEvent, OnLinesTapped);
    }

    /// <summary>
    /// Raised when the person clicks an author's avatar in a row. The chat module only raises it; what answers it (a profile card)
    /// is composed in by the head, so Chat holds no profile feature code.
    /// </summary>
    public event EventHandler<AuthorSelectedEventArgs>? AuthorSelected;

    /// <summary>
    /// Draws attachments and the attach controls (docs/design/27, items 6 and 7). Set by the head through the optional attachments module;
    /// null shows no strips and no attach button.
    /// </summary>
    public static readonly StyledProperty<IChatAttachmentPresenter?> AttachmentPresenterProperty =
        AvaloniaProperty.Register<ChatView, IChatAttachmentPresenter?>(nameof(AttachmentPresenter));

    public IChatAttachmentPresenter? AttachmentPresenter
    {
        get => GetValue(AttachmentPresenterProperty);
        set => SetValue(AttachmentPresenterProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == AttachmentPresenterProperty) ComposeAttachments();
    }

    // The attach button and the tray are bound to the chat's draft; the strips in rows that are already shown are drawn again.
    private void ComposeAttachments()
    {
        var presenter = AttachmentPresenter;
        var draft = DataContext as IChatAttachmentDraft;
        AttachButtonSlot.Content = presenter is not null && draft is not null ? presenter.CreateAttachButton(draft) : null;
        AttachButtonSlot.IsVisible = AttachButtonSlot.Content is not null;
        PendingTraySlot.Content = presenter is not null && draft is not null ? presenter.CreatePendingTray(draft) : null;
        PendingTraySlot.IsVisible = PendingTraySlot.Content is not null;
        foreach (var slot in Lines.GetVisualDescendants().OfType<ChatAttachmentSlot>()) slot.Redraw(force: true);
    }

    /// <summary>Optional command run with the clicked <see cref="ChatLine"/> as parameter, for a view that binds instead of subscribing.</summary>
    public static readonly StyledProperty<System.Windows.Input.ICommand?> AuthorSelectedCommandProperty =
        AvaloniaProperty.Register<ChatView, System.Windows.Input.ICommand?>(nameof(AuthorSelectedCommand));

    public System.Windows.Input.ICommand? AuthorSelectedCommand
    {
        get => GetValue(AuthorSelectedCommandProperty);
        set => SetValue(AuthorSelectedCommandProperty, value);
    }

    private void OnLinesTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is not Visual source) return;
        var avatar = source as ChatAvatar ?? source.FindAncestorOfType<ChatAvatar>();
        if (avatar?.DataContext is not ChatLine line) return;
        e.Handled = true;
        AuthorSelected?.Invoke(this, new AuthorSelectedEventArgs(line, avatar));
        if (AuthorSelectedCommand is { } command && command.CanExecute(line)) command.Execute(line);
    }

    private MessageListMotion? _lineMotion;
    private ButtonMotion? _sendMotion;

    /// <summary>The send button's motion while the view is loaded, for tests.</summary>
    internal ButtonMotion? SendMotion => _sendMotion;

    // Motion lives while the view is in a window, so a long-lived motion state never keeps a closed view alive.
    // The send launch plays before the send clears the draft, so it still sees the text.
    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        _lineMotion ??= MessageListMotion.Attach(Lines, item => item is ChatLine { Own: true } ? DropletKind.OwnSent : DropletKind.Arrival);
        _sendMotion ??= ButtonMotion.AttachSend(SendButton, DraftBox);
    }

    protected override void OnUnloaded(RoutedEventArgs e)
    {
        base.OnUnloaded(e);
        _lineMotion?.Dispose();
        _lineMotion = null;
        _sendMotion?.Dispose();
        _sendMotion = null;
    }

    private System.Collections.ObjectModel.ObservableCollection<ChatLine>? _watched;

    // The list shows the newest message: when lines are added the view scrolls to the last one, so a long chat never cuts the latest off.
    private void OnChatDataContextChanged(object? sender, EventArgs e)
    {
        if (_watched is not null) _watched.CollectionChanged -= OnLinesChanged;
        _watched = (DataContext as IChatViewModel)?.Lines;
        if (_watched is not null) _watched.CollectionChanged += OnLinesChanged;
        ComposeAttachments();
        ScrollToNewest();
    }

    private void OnLinesChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => ScrollToNewest();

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
