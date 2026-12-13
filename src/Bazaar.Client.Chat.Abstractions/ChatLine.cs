namespace Bazaar.Client.Chat.Abstractions;

/// <summary>One message as a chat view shows it. Immutable; built by <see cref="ChatTimeline"/>.</summary>
/// <param name="N">The message's log sequence number.</param>
/// <param name="AuthorId">Principal who wrote the message.</param>
/// <param name="Author">Display label, with the agent marker when it applies.</param>
/// <param name="Time">Local time as <c>HH:mm</c>.</param>
/// <param name="Text">Text of the current version.</param>
/// <param name="Edited">True when the message has more than one version.</param>
/// <param name="Own">True when this client sent the message.</param>
public sealed record ChatLine(long N, Guid AuthorId, string Author, string Time, string Text, bool Edited, bool Own)
{
    /// <summary>
    /// The reaction chips. The chat view model sets a stable, observable list per message so a view animates only the chips that
    /// join; a line built by <c>ChatTimeline</c> has none.
    /// </summary>
    public IReadOnlyList<ChatReaction> Reactions { get; init; } = [];

    /// <summary>
    /// The text split into plain and mention runs (docs/design/01 "Mentions"), so a view draws an <c>@name</c> the server recorded as a
    /// mention in its own colour. Empty means one plain run of <see cref="Text"/>.
    /// </summary>
    public IReadOnlyList<ChatTextSegment> Segments { get; init; } = new ChatTextRuns([]);

    /// <summary>The message's attachments (docs/design/27, GC message pipeline item 6), in the server's <c>(kind, id)</c> order. Empty when none.</summary>
    public IReadOnlyList<ChatAttachment> Attachments { get; init; } = ChatAttachmentList.Empty;

    /// <summary>True when the message has attachments.</summary>
    public bool HasAttachments => Attachments.Count > 0;

    /// <summary>Role badge text such as <c>owner</c>; null while the client has no role for the author.</summary>
    public string? Role { get; init; }

    /// <summary>Model badge text such as <c>Sonnet 5.5</c>; null for a human or while unknown.</summary>
    public string? Model { get; init; }

    /// <summary>Pre-formatted cost chip text, display only and never a gate (docs/design/23); null while no cost is known.</summary>
    public string? Cost { get; init; }

    /// <summary>The author's presence label (one of the fixed docs/design/23 labels, such as <c>working</c>); null while unknown.</summary>
    public string? Presence { get; init; }

    /// <summary>
    /// Which badge colour pair the role takes: <c>owner</c> and <c>human</c> for those principals, otherwise <c>agent</c> (an agent's
    /// role is free text, docs/design/24, so it cannot have a colour of its own). Maps to the <c>color.badge.*</c> tokens.
    /// </summary>
    public string RoleKind => Role?.Trim().ToLowerInvariant() switch
    {
        "owner" => "owner",
        "human" => "human",
        _ => "agent",
    };

    /// <summary>
    /// The hue token index (<c>color.hue.0</c> to <c>color.hue.11</c>, docs/design/93 "hue family" for presence) for the presence label,
    /// one fixed slot per docs/design/23 label; -1 for a label outside that list, which then takes the accent colour.
    /// </summary>
    public int PresenceHue => Presence?.Trim().ToLowerInvariant() switch
    {
        "working" => 1,
        "reviewing" => 3,
        "thinking" => 2,
        "in meeting" => 5,
        "researching" => 4,
        "sleeping" => 7,
        "on vacation" => 6,
        "helping another project" => 8,
        _ => -1,
    };

    public bool HasRole => !string.IsNullOrWhiteSpace(Role);

    public bool HasModel => !string.IsNullOrWhiteSpace(Model);

    public bool HasCost => !string.IsNullOrWhiteSpace(Cost);

    public bool HasPresence => !string.IsNullOrWhiteSpace(Presence);

    /// <summary>
    /// When the message was written, in the viewer's time zone (its offset is the zone's), so a view can group messages by author and
    /// time and draw date separators (docs/design/100 section 4, Messages). Null while unknown; a view then groups by author alone.
    /// </summary>
    public DateTimeOffset? At { get; init; }

    /// <summary>The time for the row header, <c>HH:mm</c>.</summary>
    public string TimeLabel => Time;

    /// <summary>Up to two capital letters for the avatar, from the author's name without the agent marker.</summary>
    public string Initials
    {
        get
        {
            string name = Author.EndsWith(" [agent]", StringComparison.Ordinal) ? Author[..^8] : Author;
            string[] words = name.Split([' ', '-', '_'], StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0) return "?";
            string letters = words.Length == 1 ? words[0][..Math.Min(2, words[0].Length)] : $"{words[0][0]}{words[1][0]}";
            return letters.ToUpperInvariant();
        }
    }

    /// <summary>Number of hue tokens the avatar draws from, <c>color.hue.0</c> to <c>color.hue.11</c>.</summary>
    public const int HueCount = 12;

    /// <summary>The avatar hue index, 0 to 11, stable for an author id across runs.</summary>
    public int AvatarHue => (AuthorId.GetHashCode() & 0x7fffffff) % HueCount;

    /// <summary>The header above the text, such as <c>[09:14] Dom-tron (edited)</c>.</summary>
    public string Header => Edited ? $"[{Time}] {Author} (edited)" : $"[{Time}] {Author}";
}

/// <summary>A run of a message's text: plain, or one mention (<c>@name</c>).</summary>
/// <param name="Text">The characters of the run.</param>
/// <param name="IsMention">True when the run is a mention the server recorded.</param>
public sealed record ChatTextSegment(string Text, bool IsMention);

/// <summary>
/// The runs of a message, compared by value so a chat view that rebuilds its lines does not see every line as changed (a
/// <see cref="ChatLine"/> is a record and compares its members).
/// </summary>
public sealed class ChatTextRuns(IReadOnlyList<ChatTextSegment> runs) : IReadOnlyList<ChatTextSegment>, IEquatable<ChatTextRuns>
{
    private readonly IReadOnlyList<ChatTextSegment> _runs = runs ?? throw new ArgumentNullException(nameof(runs));

    /// <inheritdoc />
    public int Count => _runs.Count;

    /// <inheritdoc />
    public ChatTextSegment this[int index] => _runs[index];

    /// <inheritdoc />
    public bool Equals(ChatTextRuns? other) => other is not null && _runs.SequenceEqual(other._runs);

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as ChatTextRuns);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (ChatTextSegment run in _runs) hash.Add(run);
        return hash.ToHashCode();
    }

    /// <inheritdoc />
    public IEnumerator<ChatTextSegment> GetEnumerator() => _runs.GetEnumerator();

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}
