using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Net.Http;
using Bazaar.Client.Abstractions.Wire;
using Bazaar.Client.Chat.Abstractions;
using Bazaar.Contracts.Wire;

namespace Bazaar.Client.Gc;

/// <summary>
/// The GC list the GC pane shows while no chat is open (docs/design/27-client-architecture.md, GC pane; docs/design/28-windows-client.md).
/// It holds the rows from <c>gc.list</c>, the status line, and the chat the person opened from the list. The head supplies how a chat is
/// opened and where the last-read cursor comes from; the list itself does no I/O apart from <see cref="LoadAsync"/>.
/// </summary>
public sealed class GcListViewModel : INotifyPropertyChanged
{
    /// <summary>Status when the person has no signed-in session, so the list cannot be asked for.</summary>
    public const string StatusSignedOut = "Sign in to see your group chats.";

    /// <summary>Status while the list is being fetched.</summary>
    public const string StatusLoading = "Loading your group chats...";

    /// <summary>Status when the server answered with no group chats.</summary>
    public const string StatusEmpty = "You are not in any group chats yet.";

    /// <summary>Status when the list could not be fetched.</summary>
    public const string StatusFailed = "Your group chats could not be loaded.";

    /// <summary>Status when the chosen group chat could not be opened.</summary>
    public const string StatusOpenFailed = "That group chat could not be opened.";

    private readonly Func<Guid, IChatViewModel?> _openChat;
    private readonly Func<Guid, long?> _lastRead;
    private string _status = StatusLoading;
    private IChatViewModel? _currentChat;

    /// <param name="openChat">Opens the chat for a GC and returns its view model, or null when it cannot be opened.</param>
    /// <param name="lastRead">The last-read sequence number for a GC, or null when this client holds no cursor for it.</param>
    /// <param name="currentChat">The chat already running at start, if any.</param>
    public GcListViewModel(Func<Guid, IChatViewModel?> openChat, Func<Guid, long?> lastRead, IChatViewModel? currentChat = null)
    {
        _openChat = openChat ?? throw new ArgumentNullException(nameof(openChat));
        _lastRead = lastRead ?? throw new ArgumentNullException(nameof(lastRead));
        _currentChat = currentChat;
    }

    /// <summary>
    /// The last-read sequence number this client holds for a GC: the replay cursor's <c>After</c> (the last entry it applied). Null when the
    /// client holds no cursor for the GC, so the unread count is unknown rather than zero.
    /// </summary>
    public static long? LastReadFrom(ICursorStore cursors, Guid gcId)
    {
        ArgumentNullException.ThrowIfNull(cursors);
        var after = cursors.Load(WireStreams.Gc(gcId)).After;
        return after > 0 ? after : null;
    }

    /// <summary>The rows, most recently active first, as the server sent them. Changed on the UI thread.</summary>
    public ObservableCollection<GcListItemViewModel> Items { get; } = [];

    /// <summary>The GC the server says to open by default, from the last answer.</summary>
    public Guid? DefaultGcId { get; private set; }

    /// <summary>The line above the rows: loading, empty, signed out or failed. Empty when rows are shown.</summary>
    public string Status
    {
        get => _status;
        private set => SetField(ref _status, value);
    }

    /// <summary>The chat the person opened from the list (or the one running at start). Null while the list is shown.</summary>
    public IChatViewModel? CurrentChat => _currentChat;

    /// <summary>Raised after <see cref="CurrentChat"/> changes, so the pane swaps the list for the chat.</summary>
    public event EventHandler? ChatChanged;

    /// <inheritdoc />
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Replaces the rows with an answer from the server. Call on the UI thread.</summary>
    public void Apply(GcListReply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);

        DefaultGcId = reply.DefaultGcId;
        Items.Clear();
        foreach (var item in reply.Items)
        {
            Items.Add(GcListItemViewModel.From(item, reply.DefaultGcId, _lastRead(item.GcId)));
        }

        Status = Items.Count == 0 ? StatusEmpty : string.Empty;
    }

    /// <summary>Shows a status line instead of rows. Call on the UI thread.</summary>
    public void ShowStatus(string status)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(status);
        Status = status;
    }

    /// <summary>
    /// Shows <see cref="StatusSignedOut"/> unless a chat is already running, when the line is cleared. A chat started from the dev connection (the environment's
    /// server and token) has no saved session, but it is connected, so the list must not claim the person is signed out. Call on the UI thread.
    /// </summary>
    public void ShowSignedOut()
    {
        Status = _currentChat is null ? StatusSignedOut : string.Empty;
    }

    /// <summary>Sets the chat the pane shows. Call on the UI thread.</summary>
    public void SetCurrentChat(IChatViewModel? chat)
    {
        if (ReferenceEquals(_currentChat, chat)) return;
        _currentChat = chat;
        RaisePropertyChanged(nameof(CurrentChat));
        ChatChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Opens the group chat the person picked. Returns false, and shows <see cref="StatusOpenFailed"/>, when it could not be opened.
    /// Call on the UI thread.
    /// </summary>
    public bool Choose(Guid gcId)
    {
        var chat = _openChat(gcId);
        if (chat is null)
        {
            Status = StatusOpenFailed;
            return false;
        }

        SetCurrentChat(chat);
        return true;
    }

    /// <summary>
    /// Opens the server's default group chat, else the first listed one, when no chat is running yet, so a head does not start on an empty
    /// pane. Does nothing when a chat is running or the list is empty. Returns whether a chat was opened. Call on the UI thread.
    /// </summary>
    public bool OpenInitial()
    {
        if (_currentChat is not null || Items.Count == 0) return false;
        var target = DefaultGcId is { } preferred && Items.Any(i => i.GcId == preferred) ? preferred : Items[0].GcId;
        return Choose(target);
    }

    /// <summary>
    /// Fetches the list with <paramref name="fetch"/> off the UI thread, then applies it through <paramref name="dispatch"/>. A failure
    /// shows <see cref="StatusFailed"/>. Never throws.
    /// </summary>
    /// <param name="fetch">Asks the server for the list.</param>
    /// <param name="dispatch">Runs an action on the UI thread.</param>
    /// <param name="cancellationToken">Stops the wait.</param>
    public async Task LoadAsync(Func<CancellationToken, Task<GcListReply>> fetch, Action<Action> dispatch, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fetch);
        ArgumentNullException.ThrowIfNull(dispatch);

        Status = StatusLoading;
        try
        {
            var reply = await fetch(cancellationToken).ConfigureAwait(false);
            dispatch(() => Apply(reply));
        }
        catch (Exception ex) when (ex is WireRequestException or InvalidOperationException or HttpRequestException or IOException)
        {
            dispatch(() => ShowStatus(StatusFailed));
        }
    }

    private void SetField(ref string field, string value)
    {
        if (string.Equals(field, value, StringComparison.Ordinal)) return;
        field = value;
        RaisePropertyChanged(nameof(Status));
    }

    private void RaisePropertyChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
