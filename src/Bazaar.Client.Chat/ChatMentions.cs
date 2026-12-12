using Bazaar.Client.Chat.Abstractions;
using Bazaar.Contracts.Wire;

namespace Bazaar.Client.Chat;

/// <summary>One person or agent a draft can mention.</summary>
/// <param name="PrincipalId">The id a mention span carries.</param>
/// <param name="Name">The name typed after <c>@</c>.</param>
/// <param name="IsAgent">True for an agent.</param>
public sealed record MentionSuggestion(Guid PrincipalId, string Name, bool IsAgent) : System.ComponentModel.INotifyPropertyChanged
{
    private bool _isSelected;

    /// <inheritdoc />
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    /// <summary>The name with the agent marker when it applies.</summary>
    public string Label => IsAgent ? $"{Name} [agent]" : Name;

    /// <summary>True for the suggestion Enter or Tab would take; the list draws it highlighted.</summary>
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsSelected)));
        }
    }
}

/// <summary>
/// Mentions in the draft box (docs/design/01 "Mentions"): turning typed <c>@name</c> into the structured spans <c>gc.send</c> takes, offering
/// names while typing, and splitting a posted message so its mentions can be drawn as mentions. Pure functions; no I/O.
/// Offsets count UTF-16 code units, the unit of <see cref="string"/> indexes, as the wire contract says.
/// </summary>
public static class ChatMentions
{
    private const int _maxPrefix = 40;

    /// <summary>
    /// The spans for every <c>@name</c> in <paramref name="text"/> that names a roster member. A mention starts the text or follows
    /// whitespace or an opening bracket, and the name is the longest roster name the text continues with, compared without regard to
    /// case, ending at a word boundary (so <c>@Claudette</c> is not a mention of <c>Claude</c>). Text that names nobody stays plain.
    /// </summary>
    public static IReadOnlyList<WireMentionSpan> Compose(string text, IReadOnlyList<KeyValuePair<Guid, ChatMember>> roster)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(roster);
        var spans = new List<WireMentionSpan>();
        if (roster.Count == 0) return spans;

        var byLength = roster.OrderByDescending(p => p.Value.Name.Length).ThenBy(p => p.Key).ToList();
        int i = 0;
        while (i < text.Length)
        {
            int at = text.IndexOf('@', i);
            if (at < 0) break;
            i = at + 1;
            if (at > 0 && !StartsMention(text[at - 1])) continue;

            foreach (KeyValuePair<Guid, ChatMember> member in byLength)
            {
                string name = member.Value.Name;
                if (!text.AsSpan(at + 1).StartsWith(name, StringComparison.OrdinalIgnoreCase)) continue;
                int end = at + 1 + name.Length;
                if (end < text.Length && IsNameChar(text[end])) continue;
                spans.Add(new WireMentionSpan(at, end - at, member.Key));
                i = end;
                break;
            }
        }

        return spans;
    }

    /// <summary>
    /// The names to offer for the <c>@prefix</c> the person is typing at the end of the draft, with where that token starts (the
    /// index of its <c>@</c>). Empty when the draft does not end in a mention being typed. A bare <c>@</c> offers everyone.
    /// </summary>
    public static (int Start, IReadOnlyList<MentionSuggestion> Matches) Suggest(string draft, IReadOnlyList<KeyValuePair<Guid, ChatMember>> roster)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(roster);
        int at = draft.LastIndexOf('@');
        if (at < 0 || draft.Length - at - 1 > _maxPrefix) return (-1, []);
        if (at > 0 && !StartsMention(draft[at - 1])) return (-1, []);

        string prefix = draft[(at + 1)..];
        if (prefix.Contains('\n', StringComparison.Ordinal)) return (-1, []);

        // A finished mention (the typed text already is a whole name followed by a space) is not offered again.
        var matches = roster
            .Where(p => p.Value.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Select(p => new MentionSuggestion(p.Key, p.Value.Name, p.Value.IsAgent))
            .ToList();
        return matches.Count == 0 ? (-1, []) : (at, matches);
    }

    /// <summary>The draft with the token that starts at <paramref name="start"/> replaced by <c>@name</c> and a space.</summary>
    public static string Accept(string draft, int start, MentionSuggestion pick)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(pick);
        return string.Concat(draft.AsSpan(0, start), "@", pick.Name, " ");
    }

    /// <summary>
    /// Splits a posted message into plain and mention runs so a view can draw the mentions as mentions. Only a name in
    /// <paramref name="mentionedNames"/> (the names of the principals the server recorded as mentioned) is marked, wherever the text
    /// spells it as <c>@name</c> at a word boundary.
    /// </summary>
    public static IReadOnlyList<ChatTextSegment> Segments(string text, IReadOnlyCollection<string> mentionedNames)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (mentionedNames is null || mentionedNames.Count == 0 || text.IndexOf('@', StringComparison.Ordinal) < 0)
            return [new ChatTextSegment(text, false)];

        var names = mentionedNames.Where(n => !string.IsNullOrWhiteSpace(n)).OrderByDescending(n => n.Length).ToList();
        var parts = new List<ChatTextSegment>();
        int plainFrom = 0;
        int i = 0;
        while (i < text.Length)
        {
            int at = text.IndexOf('@', i);
            if (at < 0) break;
            i = at + 1;
            if (at > 0 && !StartsMention(text[at - 1])) continue;

            foreach (string name in names)
            {
                if (!text.AsSpan(at + 1).StartsWith(name, StringComparison.OrdinalIgnoreCase)) continue;
                int end = at + 1 + name.Length;
                if (end < text.Length && IsNameChar(text[end])) continue;
                if (at > plainFrom) parts.Add(new ChatTextSegment(text[plainFrom..at], false));
                parts.Add(new ChatTextSegment(text[at..end], true));
                plainFrom = end;
                i = end;
                break;
            }
        }

        if (plainFrom < text.Length) parts.Add(new ChatTextSegment(text[plainFrom..], false));
        return parts.Count == 0 ? [new ChatTextSegment(text, false)] : parts;
    }

    private static bool StartsMention(char before) => char.IsWhiteSpace(before) || before is '(' or '[' or '{' or '"' or '\'';

    private static bool IsNameChar(char c) => char.IsLetterOrDigit(c) || c is '_' or '-';
}
