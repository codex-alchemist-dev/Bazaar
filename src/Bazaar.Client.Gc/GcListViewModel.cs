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

    /// <summary>The rail's heading until a head names the company.</summary>
    public const string DefaultHeading = "Chats";

    private readonly Func<Guid, IChatViewModel?> _openChat;
    private readonly Func<Guid, long?> _lastRead;
    private readonly GcRailSelection _selection;
    private string _status = StatusLoading;
    private string _heading = DefaultHeading;
    private IChatViewModel? _currentChat;
    private IReadOnlyList<GcListItemViewModel> _rows = [];
    private IReadOnlyList<GcRailSection> _sections = [];

    /// <param name="openChat">Opens the chat for a GC and returns its view model, or null when it cannot be opened.</param>
    /// <param name="lastRead">The last-read sequence number for a GC, or null when this client holds no cursor for it.</param>
    /// <param name="currentChat">The chat already running at start, if any.</param>
    /// <param name="currentGcId">The GC of <paramref name="currentChat"/>, when the head knows it, so the rail selects its row.</param>
    public GcListViewModel(Func<Guid, IChatViewModel?> openChat, Func<Guid, long?> lastRead, IChatViewModel? currentChat = null, Guid? currentGcId = null)
    {
        _openChat = openChat ?? throw new ArgumentNullException(nameof(openChat));
        _lastRead = lastRead ?? throw new ArgumentNullException(nameof(lastRead));
        _currentChat = currentChat;
        CurrentGcId = currentChat is null ? null : currentGcId;
        _selection = new GcRailSelection(this);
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

    /// <summary>The rows in the order they were applied (from <c>gc.list</c>, most recently active first). Changed on the UI thread.</summary>
    public ObservableCollection<GcListItemViewModel> Items { get; } = [];

    /// <summary>The rail's sections (pinned, direct messages, groups; only non-empty ones), from the last rows applied.</summary>
    public IReadOnlyList<GcRailSection> Sections => _sections;

    /// <summary>The rows in the order the rail shows them: the sections one after another. <see cref="Selection"/> indexes these.</summary>
    public IReadOnlyList<GcListItemViewModel> Rows => _rows;

    /// <summary>
    /// The rail's keyboard selection. A head registers it with its region map for <c>FocusRegion.Rail</c> (doc 100 section 3.3), so
    /// the motions and <c>ngc</c> commands drive the rail.
    /// </summary>
    public GcRailSelection Selection => _selection;

    /// <summary>The GC whose chat is open, when known; the rail selects its row.</summary>
    public Guid? CurrentGcId { get; private set; }

    /// <summary>The rail's heading: the company name once a head sets it, else <see cref="DefaultHeading"/>.</summary>
    public string Heading
    {
        get => _heading;
        set
        {
            var heading = string.IsNullOrWhiteSpace(value) ? DefaultHeading : value.Trim();
            if (string.Equals(_heading, heading, StringComparison.Ordinal)) return;
            _heading = heading;
            RaisePropertyChanged(nameof(Heading));
        }
    }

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

    /// <summary>Raised after the rows are replaced (<see cref="Items"/>, <see cref="Sections"/> and <see cref="Rows"/>), so the rail rebuilds.</summary>
    public event EventHandler? RowsChanged;

    /// <inheritdoc />
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Replaces the rows with an answer from the server. Call on the UI thread.</summary>
    public void Apply(GcListReply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);
        ApplyRows(reply.Items.Select(item => GcListItemViewModel.From(item, reply.DefaultGcId, _lastRead(item.GcId))).ToList(), reply.DefaultGcId);
    }

    /// <summary>Replaces the rows with an answer from the server and the DM peers read beside it (<see cref="GcRailPeers"/>). Call on the UI thread.</summary>
    public void Apply(GcRailFeed feed)
    {
        ArgumentNullException.ThrowIfNull(feed);
        var reply = feed.Reply;
        ApplyRows(
            reply.Items.Select(item =>
            {
                var row = GcListItemViewModel.From(item, reply.DefaultGcId, _lastRead(item.GcId));
                return feed.Peers.TryGetValue(item.GcId, out var peer) ? row with { Peer = peer } : row;
            }).ToList(),
            reply.DefaultGcId);
    }

    /// <summary>
    /// Replaces the rows with ones a source built, such as rows that carry the DM peer, the last message or pins, which <c>gc.list</c>
    /// does not send. The selection keeps its chat when it is still listed. Call on the UI thread.
    /// </summary>
    /// <param name="rows">The rows, in any order; the rail sorts them into its sections.</param>
    /// <param name="defaultGcId">The GC the server says to open by default, or null.</param>
    public void ApplyRows(IEnumerable<GcListItemViewModel> rows, Guid? defaultGcId)
    {
        ArgumentNullException.ThrowIfNull(rows);

        var previous = _selection.SelectedRow?.GcId;
        DefaultGcId = defaultGcId;
        Items.Clear();
        foreach (var row in rows)
        {
            Items.Add(row);
        }

        _sections = GcRailRows.Sections(Items);
        _rows = _sections.SelectMany(s => s.Items).ToArray();
        Status = Items.Count == 0 ? StatusEmpty : string.Empty;
        _selection.RowsReplaced(previous);
        // Rows first, so a view rebuilds before it hears the selection changed.
        RowsChanged?.Invoke(this, EventArgs.Empty);
        _selection.RaiseChanged();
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
    public void SetCurrentChat(IChatViewModel? chat) => SetCurrentChat(chat, null);

    /// <summary>Sets the chat the pane shows and the GC it belongs to, so the rail selects that row. Call on the UI thread.</summary>
    /// <param name="chat">The chat to show, or null for none.</param>
    /// <param name="gcId">The chat's GC, or null when unknown.</param>
    public void SetCurrentChat(IChatViewModel? chat, Guid? gcId)
    {
        // Without an id, the same chat keeps the one it had; another chat's GC is unknown.
        var id = chat is null ? null : gcId ?? (ReferenceEquals(chat, _currentChat) ? CurrentGcId : null);
        var idChanged = CurrentGcId != id;
        CurrentGcId = id;
        if (!ReferenceEquals(_currentChat, chat))
        {
            _currentChat = chat;
            RaisePropertyChanged(nameof(CurrentChat));
            ChatChanged?.Invoke(this, EventArgs.Empty);
        }

        if (idChanged || id is not null)
        {
            _selection.FollowOpen();
        }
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

        // A chat that opened clears an earlier "could not be opened" line.
        if (string.Equals(Status, StatusOpenFailed, StringComparison.Ordinal)) Status = string.Empty;
        SetCurrentChat(chat, gcId);
        return true;
    }

    /// <summary>
    /// Opens the server's default group chat, else the rail's first row, when no chat is running yet, so a head does not start on an empty
    /// pane. Does nothing when a chat is running or the list is empty. Returns whether a chat was opened. Call on the UI thread.
    /// </summary>
    public bool OpenInitial()
    {
        if (_currentChat is not null || Items.Count == 0) return false;
        var target = DefaultGcId is { } preferred && Items.Any(i => i.GcId == preferred) ? preferred : (Rows.Count > 0 ? Rows[0] : Items[0]).GcId;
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

    /// <summary>Like <see cref="LoadAsync(Func{CancellationToken, Task{GcListReply}}, Action{Action}, CancellationToken)"/>, with the DM peers (<see cref="GcStartChoice.FetchRailAsync"/>).</summary>
    public async Task LoadAsync(Func<CancellationToken, Task<GcRailFeed>> fetch, Action<Action> dispatch, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fetch);
        ArgumentNullException.ThrowIfNull(dispatch);

        Status = StatusLoading;
        try
        {
            var feed = await fetch(cancellationToken).ConfigureAwait(false);
            dispatch(() => Apply(feed));
        }
        catch (Exception ex) when (ex is WireRequestException or InvalidOperationException or HttpRequestException or IOException or OperationCanceledException or FormatException)
        {
            dispatch(() => ShowStatus(StatusFailed));
        }
    }

    private void SetField(ref string field, string value, [System.Runtime.CompilerServices.CallerMemberName] string name = "")
    {
        if (string.Equals(field, value, StringComparison.Ordinal)) return;
        field = value;
        RaisePropertyChanged(name);
    }

    private void RaisePropertyChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
