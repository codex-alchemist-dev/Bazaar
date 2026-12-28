using System.Globalization;
using Bazaar.Client.Chat.Abstractions;
using Bazaar.Contracts.Wire;

namespace Bazaar.Client.Chat;

/// <summary>
/// The messages of one group chat as the client holds them. Each sequence number keeps its newest version (higher
/// <c>ev</c> wins), and the lines come out in sequence order. Thread-safe; no I/O.
/// </summary>
/// <param name="members">Display names by principal id. Unknown authors show the first eight characters of their id.</param>
/// <param name="ownName">Label for messages this client sent.</param>
/// <param name="zone">Time zone for the header's clock time.</param>
public sealed class ChatTimeline(IReadOnlyDictionary<Guid, ChatMember> members, string ownName, TimeZoneInfo zone)
{
    /// <summary>The author id of system posts (reminders, review requests, pings): the nil id, as the server writes them.</summary>
    public static readonly Guid SystemAuthorId = Guid.Empty;

    /// <summary>The label a system post shows when the server gave no name for it (wire <c>authorName</c> is null for system authors).</summary>
    public const string SystemName = "System";

    private readonly IReadOnlyDictionary<Guid, ChatMember> _members = members ?? throw new ArgumentNullException(nameof(members));
    private readonly string _ownName = ownName ?? throw new ArgumentNullException(nameof(ownName));
    private readonly TimeZoneInfo _zone = zone ?? throw new ArgumentNullException(nameof(zone));
    private readonly Dictionary<long, WireGcMessage> _messages = [];
    private readonly HashSet<long> _own = [];
    private readonly Lock _gate = new();

    /// <summary>The label of messages this client sent: the reader's own display name, so a view can tell a mention of them.</summary>
    public string OwnName => _ownName;

    /// <summary>Applies one message version. Returns false when it is older than or the same as the held version.</summary>
    public bool Apply(WireGcMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        lock (_gate)
        {
            if (_messages.TryGetValue(message.N, out WireGcMessage? held) && held.Ev >= message.Ev) return false;
            _messages[message.N] = message;
            return true;
        }
    }

    /// <summary>Marks a sequence number as sent by this client, so it shows under the own label.</summary>
    public void MarkOwn(long n)
    {
        lock (_gate) _own.Add(n);
    }

    /// <summary>The current version of every message, oldest first.</summary>
    public IReadOnlyList<ChatLine> Lines()
    {
        lock (_gate)
        {
            return _messages.Values
                .OrderBy(m => m.N)
                .Select(m => ToLine(m, _own.Contains(m.N)))
                .ToList();
        }
    }

    /// <summary>The plain display name of a principal (no agent marker), or the first eight characters of its id when unknown.</summary>
    public string NameOf(Guid principalId)
    {
        if (_members.TryGetValue(principalId, out ChatMember? known)) return known.Name;
        if (principalId == SystemAuthorId) return SystemName;
        lock (_gate)
        {
            string? name = _messages.Values.LastOrDefault(m => m.AuthorId == principalId && !string.IsNullOrWhiteSpace(m.AuthorName))?.AuthorName;
            return name ?? principalId.ToString("N", CultureInfo.InvariantCulture)[..8];
        }
    }

    private ChatLine ToLine(WireGcMessage message, bool own)
    {
        string author;
        if (own) author = _ownName;
        else if (_members.TryGetValue(message.AuthorId, out ChatMember? known)) author = known.Label;
        else if (!string.IsNullOrWhiteSpace(message.AuthorName)) author = string.IsNullOrWhiteSpace(message.AuthorModel) ? message.AuthorName : message.AuthorName + " [agent]";
        else if (message.AuthorId == SystemAuthorId) author = SystemName;
        else author = message.AuthorId.ToString("N", CultureInfo.InvariantCulture)[..8];

        DateTimeOffset local = TimeZoneInfo.ConvertTime(message.Ts, _zone);
        string time = local.ToString("HH:mm", CultureInfo.InvariantCulture);
        return new ChatLine(message.N, message.AuthorId, author, time, message.Text, message.Edited, own)
        {
            GcId = message.GcId,
            MessageId = message.MessageId,
            At = local,
            Role = string.IsNullOrWhiteSpace(message.AuthorRole) ? null : message.AuthorRole,
            Model = string.IsNullOrWhiteSpace(message.AuthorModel) ? null : message.AuthorModel,
            Cost = FormatCost(message.CostAmount, message.CostUnit),
            Segments = Segments(message),
            Attachments = message.Refs is { Count: > 0 } refs
                ? new ChatAttachmentList([.. refs.Select(r => new ChatAttachment(r.Kind, r.Id, string.IsNullOrWhiteSpace(r.Snapshot) ? "{}" : r.Snapshot))])
                : ChatAttachmentList.Empty,
        };
    }

    // The mentions the server recorded, by the names this client knows for them.
    private ChatTextRuns Segments(WireGcMessage message)
    {
        if (message.Mentions is not { Count: > 0 }) return new ChatTextRuns([]);
        var names = message.Mentions.Select(NameOf).ToList();
        return new ChatTextRuns(ChatMentions.Segments(message.Text, names));
    }

    /// <summary>Display-only cost chip text (docs/design/23); null while the cost is unknown, never a zero for unknown.</summary>
    private static string? FormatCost(decimal? amount, string? unit)
    {
        if (amount is null || string.IsNullOrWhiteSpace(unit)) return null;
        string number = amount.Value.ToString(amount.Value < 0.01m ? "0.0000" : "0.00", CultureInfo.InvariantCulture);
        return string.Equals(unit, "usd", StringComparison.OrdinalIgnoreCase) ? "$" + number : number + " " + unit;
    }
}
