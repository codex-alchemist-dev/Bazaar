using Bazaar.Client.Abstractions.Wire;
using Bazaar.Client.Chat.Abstractions;
using Bazaar.Client.Presence;
using Bazaar.Client.Presence.Abstractions;
using Bazaar.Contracts.Wire;

namespace Bazaar.Client.Chat;

/// <summary>
/// Connects one group chat to a <see cref="WireClient"/>: subscribes, folds incoming messages into a
/// <see cref="ChatTimeline"/>, and sends. <see cref="Changed"/> is raised on a background thread; heads marshal it to
/// their UI thread.
/// </summary>
public sealed class GcChatSession : IAsyncDisposable
{
    private readonly WireClient _client;
    private readonly ChatConnectionSettings _settings;
    private readonly CancellationTokenSource _cts = new();
    private Task _run = Task.CompletedTask;
    private Task _pump = Task.CompletedTask;
    private string _status = StatusText(ChatLinkState.Connecting, null);
    private int _link = (int)ChatLinkState.Connecting;
    private readonly Lock _typingGate = new();
    private DateTimeOffset _typingSentAt = DateTimeOffset.MinValue;
    private bool _typingActive;

    /// <param name="client">The wire client that carries the group chat's stream.</param>
    /// <param name="settings">Which group chat to show.</param>
    /// <param name="timeline">Holds the messages; the session fills it.</param>
    /// <param name="roster">The roster the timeline labels from, so a members answer relabels the lines; a new empty one when omitted.</param>
    public GcChatSession(WireClient client, ChatConnectionSettings settings, ChatTimeline timeline, ChatRosterDictionary? roster = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        Timeline = timeline ?? throw new ArgumentNullException(nameof(timeline));
        Roster = roster ?? new ChatRosterDictionary();
        Reactions = new WireChatReactionSource(settings.GcId, () => _client.PrincipalId);
        Typing = new WireChatTypingSource(settings.GcId, Timeline.NameOf);
        // Agent presence (docs/design/23) rides the same connection: a snapshot after every connect, then deltas.
        PresenceReceiver = new PresenceReceiver(ct => _client.RequestAsync<PresenceSnapshotRequest, PresenceSnapshot>(WireTypes.PresenceSnapshot, new PresenceSnapshotRequest(), ct));
    }

    /// <summary>What this connection knows about each agent's presence; feeds the presence dot on a message.</summary>
    public IAgentPresenceView PresenceView => PresenceReceiver;

    private PresenceReceiver PresenceReceiver { get; }

    private int _presenceDisposed;

    /// <summary>
    /// How often this client refreshes its own typing signal while the person types. Half the server's default lifetime for a
    /// signal (<c>wire.typing_ttl_s</c>, 5 s), so one lost refresh does not drop the indicator.
    /// </summary>
    public static readonly TimeSpan TypingRefresh = TimeSpan.FromMilliseconds(2500);

    /// <summary>Reactions on the messages of this group chat, from the wire.</summary>
    public WireChatReactionSource Reactions { get; }

    /// <summary>Who is typing in this group chat, from the wire.</summary>
    public WireChatTypingSource Typing { get; }

    /// <summary>The members of this group chat, from <c>gc.members</c>; what a typed <c>@name</c> is resolved against.</summary>
    public ChatRosterDictionary Roster { get; }

    /// <summary>Raised after the timeline or the status changes.</summary>
    public event EventHandler? Changed;

    /// <summary>The messages of this group chat.</summary>
    public ChatTimeline Timeline { get; }

    /// <summary>
    /// The connection in plain words (doc 101 section 1.1, plain copy): "Connecting", "Connected", "Disconnected", or, when the server
    /// stopped the chat, a sentence that says what happened and what to do. See <see cref="StatusText"/>.
    /// </summary>
    public string Status
    {
        get => Volatile.Read(ref _status);
        private set => Volatile.Write(ref _status, value);
    }

    /// <summary>The state of the connection; <see cref="Status"/> words it.</summary>
    public ChatLinkState Link => (ChatLinkState)Volatile.Read(ref _link);

    /// <summary>The words for a connection state; a stop names its reason and the next step.</summary>
    /// <param name="link">The state.</param>
    /// <param name="stopped">Why the client stopped, for <see cref="ChatLinkState.Stopped"/>.</param>
    public static string StatusText(ChatLinkState link, WireClientStopReason? stopped) => link switch
    {
        ChatLinkState.Connecting => "Connecting",
        ChatLinkState.Live => "Connected",
        ChatLinkState.Closed => "Disconnected",
        _ => stopped switch
        {
            WireClientStopReason.UpgradeRequired => "This version of Bazaar is too old for the server. Update the app to keep chatting.",
            WireClientStopReason.AuthFailed => "The server refused your sign-in, or it has expired. Sign in again to keep chatting.",
            WireClientStopReason.Revoked => "This device was signed out by the server. Sign in again to keep chatting.",
            _ => "The chat stopped. Restart Bazaar to reconnect.",
        },
    };

    private void SetLink(ChatLinkState link, WireClientStopReason? stopped)
    {
        Volatile.Write(ref _link, (int)link);
        Status = StatusText(link, stopped);
    }

    /// <summary>Subscribes to the group chat and starts the connection and the receive loop. Replays from the stored cursor.</summary>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        _client.ReactionReceived += OnReaction;
        _client.TypingReceived += OnTyping;
        _client.Connected += OnConnected;
        _client.PresenceUpdateReceived += PresenceReceiver.Apply;
        await _client.SubscribeAsync(WireStreams.Gc(_settings.GcId), cancellationToken);
        await _client.SubscribeAsync(WireStreams.Presence, cancellationToken);
        _run = RunAsync(_cts.Token);
        _pump = PumpAsync(_cts.Token);
    }

    /// <summary>Sends a message to the group chat and marks it as this client's own.</summary>
    /// <exception cref="WireRequestException">The server refused the message.</exception>
    public Task SendAsync(string text, CancellationToken cancellationToken = default) => SendAsync(text, null, cancellationToken);

    /// <summary>
    /// Sends a message with attachments (wire 1.6, docs/design/01 "Attachments"): the server writes the message and its references together,
    /// or refuses both.
    /// </summary>
    /// <exception cref="WireRequestException">The server refused the message or an attachment.</exception>
    public async Task SendAsync(string text, IReadOnlyList<ChatAttachment>? attachments, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        // A typed @name that names a member becomes a structured span (docs/design/01 "Mentions"); text that names nobody is sent plain.
        var spans = ChatMentions.Compose(text, Roster.Members());
        List<WirePostRef>? refs = attachments is { Count: > 0 }
            ? [.. attachments.Select(a => new WirePostRef(a.Kind, a.Id, a.MediaType, a.Kind == "blob" ? a.Label : null))]
            : null;
        var sent = await _client.RequestAsync<GcSend, GcSendResult>(
            WireTypes.GcSend, new GcSend(_settings.GcId, text, null, null, spans.Count > 0 ? spans : null, refs), cancellationToken);
        Timeline.MarkOwn(sent.N);
        Raise();
    }

    /// <summary>
    /// Adds or removes this client's reaction on a message. The local state follows at once and the server's live event repeats it
    /// harmlessly.
    /// </summary>
    /// <exception cref="WireRequestException">The server refused the reaction (not a member, a limit, a bad emoji).</exception>
    public async Task ReactAsync(long n, string emoji, bool add, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(emoji);
        var result = await _client.RequestAsync<GcReact, GcReactResult>(
            WireTypes.GcReact, new GcReact(_settings.GcId, n, emoji, add), cancellationToken);
        if (result.Changed && _client.PrincipalId is { } self)
            Reactions.Apply(new WireGcReaction(_settings.GcId, n, emoji, self, add, DateTimeOffset.UtcNow));
    }

    /// <summary>Adds this client's reaction when it is not there, removes it when it is.</summary>
    /// <exception cref="WireRequestException">The server refused the reaction.</exception>
    public Task ToggleReactionAsync(long n, string emoji, CancellationToken cancellationToken = default) =>
        ReactAsync(n, emoji, !Reactions.Reactions(n).Any(r => r.Emoji == emoji && r.Mine), cancellationToken);

    /// <summary>
    /// Tells the server this client's person is typing (<paramref name="typing"/> true) or stopped. Refreshes are sent at most every
    /// <see cref="TypingRefresh"/>; a stop is sent once. Never throws for a refused or lost signal: the indicator is only a hint.
    /// </summary>
    public async Task NotifyTypingAsync(bool typing, CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow;
        lock (_typingGate)
        {
            if (typing && _typingActive && now - _typingSentAt < TypingRefresh) return;
            if (!typing && !_typingActive) return;
            _typingActive = typing;
            _typingSentAt = now;
        }

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            await _client.RequestAsync<GcTyping, GcTypingResult>(WireTypes.GcTyping, new GcTyping(_settings.GcId, typing), timeout.Token);
        }
        catch (Exception ex) when (ex is WireRequestException or OperationCanceledException)
        {
            // A refused, lost or late signal costs a few seconds of indicator and nothing else.
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        _client.ReactionReceived -= OnReaction;
        _client.TypingReceived -= OnTyping;
        _client.Connected -= OnConnected;
        _client.PresenceUpdateReceived -= PresenceReceiver.Apply;
        if (Interlocked.Exchange(ref _presenceDisposed, 1) == 0) PresenceReceiver.Dispose();
        Typing.Dispose();
        // Cancelling twice is harmless; the source itself is never disposed, so a second call stays safe.
        await _cts.CancelAsync();
        try
        {
            await Task.WhenAll(_run, _pump).WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (Exception ex) when (ex is OperationCanceledException or TimeoutException)
        {
        }
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        SetLink(ChatLinkState.Live, null);
        Raise();
        try
        {
            await _client.RunAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
        }

        WireClientStopReason? stopped = _client.Stopped;
        SetLink(stopped is null or WireClientStopReason.Cancelled ? ChatLinkState.Closed : ChatLinkState.Stopped, stopped);
        Raise();
    }

    private async Task PumpAsync(CancellationToken cancellationToken)
    {
        try
        {
            await foreach (WireGcMessage message in _client.Messages.ReadAllAsync(cancellationToken))
            {
                if (message.GcId != _settings.GcId) continue;
                Typing.Clear(message.AuthorId);
                if (Timeline.Apply(message)) Raise();
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void OnReaction(WireGcReaction reaction) => Reactions.Apply(reaction);

    private void OnTyping(PresenceTyping signal) => Typing.Apply(signal);

    // Reactions are not replayed with the stream, so every connection fetches the folded state. The receive loop answers requests,
    // so the fetch runs off it.
    private void OnConnected()
    {
        _ = Task.Run(() => RefreshRosterAsync(_cts.Token));
        _ = Task.Run(() => LoadNewestPageAsync(_cts.Token));
        _ = Task.Run(() => RefreshReactionsAsync(_cts.Token));
        _ = Task.Run(async () =>
        {
            try
            {
                await PresenceReceiver.RefreshAsync(_cts.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // A refused or failed snapshot leaves the held rows as they are; the next gap or reconnect asks again.
            }
        });
    }

    /// <summary>
    /// Asks the server who is in this group chat and swaps the roster. A refused or lost answer leaves the roster as it was, so a
    /// mention typed meanwhile is simply plain text. Never throws for those; the draft box asks again when a mention starts.
    /// </summary>
    public async Task RefreshRosterAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            var reply = await _client.RequestAsync<GcMembersRequest, GcMembersReply>(
                WireTypes.GcMembers, new GcMembersRequest(_settings.GcId), timeout.Token);
            Roster.Replace(reply.Items);
            Raise();
        }
        catch (Exception ex) when (ex is WireRequestException or OperationCanceledException)
        {
        }
    }

    /// <summary>How many of the newest messages a chat loads when it connects (doc 27: history pages backward with <c>gc.history</c>).</summary>
    public const int HistoryPageSize = 50;

    /// <summary>
    /// Loads the newest page of the chat (doc 27 "GC message pipeline"; doc 02 <c>gc.history { before, limit }</c>). The stored cursor
    /// only replays what came after it, so a chat opened again, or opened for the first time on a device whose cursor is ahead, would
    /// otherwise start empty. The timeline drops versions it already holds. A refused or lost page leaves the timeline as it was.
    /// </summary>
    public async Task LoadNewestPageAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            var page = await _client.RequestAsync<GcHistory, GcPage>(
                WireTypes.GcHistory, new GcHistory(_settings.GcId, long.MaxValue, HistoryPageSize), timeout.Token);
            var changed = false;
            foreach (var message in page.Items.Where(m => m.GcId == _settings.GcId))
            {
                changed |= Timeline.Apply(message);
            }

            if (changed) Raise();
        }
        catch (Exception ex) when (ex is WireRequestException or OperationCanceledException)
        {
        }
    }

    private async Task RefreshReactionsAsync(CancellationToken cancellationToken)
    {
        Reactions.BeginLoad();
        try
        {
            // Events are held while the snapshot loads, so a server that never answers must not hold them for good.
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            var reply = await WireChatReactionSource.FetchAllAsync(
                (after, token) => _client.RequestAsync<GcReactionsRequest, GcReactionsReply>(
                    WireTypes.GcReactions, new GcReactionsRequest(_settings.GcId, after), token),
                timeout.Token);
            Reactions.Load(reply);
        }
        catch (Exception ex) when (ex is WireRequestException or OperationCanceledException)
        {
            Reactions.AbortLoad();
        }
    }

    private void Raise() => Changed?.Invoke(this, EventArgs.Empty);
}

/// <summary>The state of a chat's connection (the words are <see cref="GcChatSession.Status"/>).</summary>
public enum ChatLinkState
{
    /// <summary>Starting; nothing received yet.</summary>
    Connecting,

    /// <summary>Running.</summary>
    Live,

    /// <summary>Ended because the chat was closed (another chat opened, or the window closed).</summary>
    Closed,

    /// <summary>The server stopped it for a reason the person has to act on (an update, a new sign-in).</summary>
    Stopped,
}
