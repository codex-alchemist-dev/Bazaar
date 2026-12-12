using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Bazaar.Client.Abstractions.Wire;
using Bazaar.Client.Chat.Abstractions;
using Bazaar.Client.Presence.Abstractions;

namespace Bazaar.Client.Chat;

/// <summary>
/// State behind the chat view: the lines, the draft and the status. Pure apart from the injected dispatcher, so
/// tests run it without a window.
/// </summary>
public sealed class ChatViewModel : IChatViewModel
{
    private readonly GcChatSession _session;
    private readonly Action<Action> _dispatch;
    private string _draft = string.Empty;
    private string _status = string.Empty;
    private string? _error;
    private readonly IChatReactionSource? _reactions;
    private readonly IChatTypingSource? _typing;
    private readonly IAgentPresenceView? _presence;
    private readonly Dictionary<long, ReactionList> _reactionLists = [];
    private string _typingLabel = string.Empty;
    private int _mentionStart = -1;
    private int _selectedMention = -1;
    private DateTimeOffset _rosterAskedAt = DateTimeOffset.MinValue;

    /// <param name="session">The group chat to show.</param>
    /// <param name="dispatch">Runs an action on the UI thread. Defaults to running it inline.</param>
    /// <param name="reactions">Where reaction chips come from, or null for none.</param>
    /// <param name="typing">Who is typing, or null for nobody.</param>
    /// <param name="presence">What the client knows of each agent's presence, or null for none; it fills the presence dot on a message.</param>
    public ChatViewModel(GcChatSession session, Action<Action>? dispatch = null, IChatReactionSource? reactions = null, IChatTypingSource? typing = null, IAgentPresenceView? presence = null)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _dispatch = dispatch ?? (action => action());
        _reactions = reactions;
        _typing = typing;
        _presence = presence;
        _session.Changed += OnSessionChanged;
        if (_reactions is not null) _reactions.Changed += OnReactionsChanged;
        if (_typing is not null) _typing.Changed += OnTypingChanged;
        if (_presence is not null) _presence.Changed += OnPresenceChanged;
        UpdateTyping();
        Refresh();
    }

    /// <inheritdoc />
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>The lines, oldest first.</summary>
    public ObservableCollection<ChatLine> Lines { get; } = [];

    /// <summary>The text being typed.</summary>
    public string Draft
    {
        get => _draft;
        set
        {
            if (_draft == value) return;
            SetProperty(ref _draft, value);
            UpdateMentionSuggestions();

            // Typing is a hint to the other members: a non-empty draft is a start or refresh (the session throttles it), an empty one a stop.
            _ = _session.NotifyTypingAsync(value.Trim().Length > 0);
        }
    }

    /// <summary>
    /// The names offered for the <c>@</c> being typed at the end of the draft (docs/design/01 "Mentions"); empty when none is being typed.
    /// </summary>
    public ObservableCollection<MentionSuggestion> MentionSuggestions { get; } = [];

    /// <summary>True while <see cref="MentionSuggestions"/> has names, so the view shows the list.</summary>
    public bool HasMentionSuggestions => MentionSuggestions.Count > 0;

    /// <summary>Index into <see cref="MentionSuggestions"/> that Enter or Tab would accept; -1 when none is offered.</summary>
    public int SelectedMentionIndex
    {
        get => _selectedMention;
        set
        {
            SetProperty(ref _selectedMention, value);
            for (int i = 0; i < MentionSuggestions.Count; i++) MentionSuggestions[i].IsSelected = i == value;
        }
    }

    /// <summary>Moves the highlighted suggestion by <paramref name="delta"/>, wrapping at both ends.</summary>
    public void MoveMentionSelection(int delta)
    {
        if (MentionSuggestions.Count == 0) return;
        SelectedMentionIndex = (((_selectedMention + delta) % MentionSuggestions.Count) + MentionSuggestions.Count) % MentionSuggestions.Count;
    }

    /// <summary>
    /// Puts the chosen name into the draft in place of the <c>@prefix</c> being typed, then closes the list. With no pick, takes the
    /// highlighted one. Returns false when nothing is offered.
    /// </summary>
    public bool AcceptMention(MentionSuggestion? pick = null)
    {
        if (_mentionStart < 0 || MentionSuggestions.Count == 0) return false;
        pick ??= MentionSuggestions[Math.Clamp(_selectedMention, 0, MentionSuggestions.Count - 1)];
        Draft = ChatMentions.Accept(_draft, _mentionStart, pick);
        return true;
    }

    /// <summary>Closes the suggestion list without changing the draft.</summary>
    public void DismissMentions()
    {
        _mentionStart = -1;
        ClearSuggestions();
    }

    private void UpdateMentionSuggestions()
    {
        var (start, matches) = ChatMentions.Suggest(_draft, _session.Roster.Members());
        if (start < 0)
        {
            // A just-typed @ the roster cannot answer yet may be a member the roster has not seen (hired a moment ago): ask again, at most
            // every few seconds, and the next keystroke sees the answer.
            if (_draft.EndsWith('@') && DateTimeOffset.UtcNow - _rosterAskedAt > TimeSpan.FromSeconds(5))
            {
                _rosterAskedAt = DateTimeOffset.UtcNow;
                _ = _session.RefreshRosterAsync();
            }

            DismissMentions();
            return;
        }

        _mentionStart = start;
        if (MentionSuggestions.Select(m => m.PrincipalId).SequenceEqual(matches.Select(m => m.PrincipalId))) return;
        MentionSuggestions.Clear();
        foreach (MentionSuggestion match in matches) MentionSuggestions.Add(match);
        SelectedMentionIndex = 0;
        OnPropertyChanged(nameof(HasMentionSuggestions));
    }

    private void ClearSuggestions()
    {
        if (MentionSuggestions.Count == 0) return;
        MentionSuggestions.Clear();
        SelectedMentionIndex = -1;
        OnPropertyChanged(nameof(HasMentionSuggestions));
    }

    /// <summary>The session status line.</summary>
    public string Status
    {
        get => _status;
        private set => SetProperty(ref _status, value);
    }

    /// <summary>The typing line, such as <c>Charles is typing</c>, or empty when nobody types.</summary>
    public string TypingLabel
    {
        get => _typingLabel;
        private set
        {
            if (_typingLabel == value) return;
            SetProperty(ref _typingLabel, value);
            OnPropertyChanged(nameof(IsTyping));
        }
    }

    /// <summary>True while someone is typing, so the view shows the typing dots.</summary>
    public bool IsTyping => _typingLabel.Length > 0;

    /// <summary>The last send error, or null.</summary>
    public string? Error
    {
        get => _error;
        private set => SetProperty(ref _error, value);
    }

    /// <summary>Sends the draft. A refused send keeps the text so nothing is lost.</summary>
    public async Task SendDraftAsync(CancellationToken cancellationToken = default)
    {
        string text = Draft.Trim();
        if (text.Length == 0) return;

        Draft = string.Empty;
        try
        {
            await _session.SendAsync(text, cancellationToken);
            Error = null;
        }
        catch (WireRequestException ex)
        {
            Draft = text;
            Error = $"Send failed: {ex.Error.Code}";
        }
    }

    /// <summary>Rebuilds the lines and status from the session. Call on the UI thread.</summary>
    public void Refresh()
    {
        var lines = _session.Timeline.Lines();
        if (_reactions is not null) lines = [.. lines.Select(l => l with { Reactions = ListFor(l.N) })];
        if (_presence is not null) lines = [.. lines.Select(l => l with { Presence = PresenceLabel(l.AuthorId) })];
        Merge(lines);
        Status = _session.Status;
    }

    // Keeps the collection stable across refreshes: a line already shown stays (or is replaced when edited) and only new lines are
    // added, so the view can tell a live arrival from a reload and animate only the arrival. Any other shape rebuilds the collection.
    private void Merge(IReadOnlyList<ChatLine> lines)
    {
        int shared = Math.Min(Lines.Count, lines.Count);
        for (int i = 0; i < shared; i++)
        {
            if (Lines[i].N != lines[i].N)
            {
                Lines.Clear();
                foreach (ChatLine line in lines) Lines.Add(line);
                return;
            }
        }

        if (lines.Count < Lines.Count)
        {
            Lines.Clear();
            foreach (ChatLine line in lines) Lines.Add(line);
            return;
        }

        for (int i = 0; i < shared; i++)
        {
            if (Lines[i] != lines[i]) Lines[i] = lines[i];
        }

        for (int i = shared; i < lines.Count; i++) Lines.Add(lines[i]);
    }

    // One stable list per message, synced from the source, so a chip that joins or leaves is a collection edit the view animates.
    private ReactionList ListFor(long n)
    {
        if (_reactionLists.TryGetValue(n, out ReactionList? list)) return list;
        list = new ReactionList();
        list.SyncTo(_reactions!.Reactions(n));
        _reactionLists[n] = list;
        return list;
    }

    private void OnReactionsChanged(object? sender, long n) =>
        _dispatch(() =>
        {
            if (_reactionLists.TryGetValue(n, out ReactionList? list)) list.SyncTo(_reactions!.Reactions(n));
        });

    // Only agents have a presence row; a human author has none, so the dot stays hidden for them. "unknown" says nothing, so it hides too.
    private string? PresenceLabel(Guid authorId) =>
        _presence?.TryGetRow(authorId) is { Presence: { Length: > 0 } label } && label != "unknown" ? label : null;

    private void OnPresenceChanged(Guid agentId) => _dispatch(Refresh);

    private void OnTypingChanged(object? sender, EventArgs e) => _dispatch(UpdateTyping);

    private void UpdateTyping()
    {
        var names = _typing?.Typers ?? [];
        TypingLabel = names.Count switch
        {
            0 => string.Empty,
            1 => $"{names[0]} is typing",
            2 => $"{names[0]} and {names[1]} are typing",
            _ => "Several people are typing",
        };
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _session.Changed -= OnSessionChanged;
        if (_reactions is not null) _reactions.Changed -= OnReactionsChanged;
        if (_typing is not null) _typing.Changed -= OnTypingChanged;
        if (_presence is not null) _presence.Changed -= OnPresenceChanged;
    }

    private void OnSessionChanged(object? sender, EventArgs e) => _dispatch(Refresh);

    private void SetProperty<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        OnPropertyChanged(name);
    }

    private void OnPropertyChanged(string? name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
