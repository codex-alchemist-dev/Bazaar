using System.Globalization;
using System.Text;

namespace Bazaar.Client.Gc;

/// <summary>
/// What a rail row says, worked out without a view (doc 100 section 4, Rail; doc 101 section 1.1): the preview line, the unread pill,
/// the agent state's words, the sections and their order. The rail view and its tests share these, so the copy has one source.
/// </summary>
public static class GcRailRows
{
    /// <summary>The highest count a pill spells out; more reads "99+".</summary>
    public const int PillCap = 99;

    /// <summary>Label of the pinned section.</summary>
    public const string PinnedLabel = "Pinned";

    /// <summary>Label of the direct messages section.</summary>
    public const string DirectMessagesLabel = "Direct messages";

    /// <summary>Label of the groups section.</summary>
    public const string GroupsLabel = "Groups";

    /// <summary>The preview line of a chat with no entries yet.</summary>
    public const string NoMessagesYet = "No messages yet";


    /// <summary>
    /// The row's second line: the last message as "Name: text" on one line (line breaks and runs of spaces fold into one space). Without
    /// a known last message: "No messages yet" for a chat with no activity, the member count for a group, and nothing for a DM, whose
    /// title already names the person.
    /// </summary>
    public static string? Preview(GcListItemViewModel item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.LastMessage is { } last)
        {
            var text = Fold(last.Text);
            var author = last.Author.Trim();
            if (author.Length == 0) return text;
            return text.Length == 0 ? author : author + ": " + text;
        }

        if (item.LastActivity is null) return NoMessagesYet;
        if (item.IsDirectMessage) return null;
        return item.MemberCount == 1 ? "1 member" : item.MemberCount.ToString(CultureInfo.InvariantCulture) + " members";
    }

    /// <summary>
    /// Which pill the row shows: the accent pill when unread messages mention the person, a neutral pill for other unread messages, none
    /// when nothing is unread or the count is unknown.
    /// </summary>
    public static GcUnreadPill Pill(GcListItemViewModel item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.MentionCount > 0) return GcUnreadPill.Mention;
        return item.UnreadCount is > 0 ? GcUnreadPill.Plain : GcUnreadPill.None;
    }

    /// <summary>The number in the pill: the unread count (at least the mention count), capped at "99+". Empty when there is no pill.</summary>
    public static string PillText(GcListItemViewModel item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (Pill(item) == GcUnreadPill.None) return string.Empty;
        var count = Math.Max(item.UnreadCount ?? 0, item.MentionCount);
        return count > PillCap ? PillCap.ToString(CultureInfo.InvariantCulture) + "+" : count.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>An agent state in words, sentence case: "Working", "Idle", "Waiting on you". The dot's accessible name.</summary>
    public static string StateName(GcAgentState state) => state switch
    {
        GcAgentState.Working => "Working",
        GcAgentState.Idle => "Idle",
        GcAgentState.WaitingOnYou => "Waiting on you",
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, null),
    };

    /// <summary>
    /// The rail's sections in display order: pinned chats, then direct messages, then groups, each only when it has rows. Inside a
    /// section the most recently active chat comes first and chats with no activity last; ties keep the order they came in.
    /// </summary>
    public static IReadOnlyList<GcRailSection> Sections(IEnumerable<GcListItemViewModel> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var all = items.ToList();
        var sections = new List<GcRailSection>(3);
        Add(sections, GcRailSectionKind.Pinned, PinnedLabel, all.Where(i => i.IsPinned));
        Add(sections, GcRailSectionKind.DirectMessages, DirectMessagesLabel, all.Where(i => !i.IsPinned && i.IsDirectMessage));
        Add(sections, GcRailSectionKind.Groups, GroupsLabel, all.Where(i => !i.IsPinned && !i.IsDirectMessage));
        return sections;
    }

    // One line: every run of whitespace, line breaks included, becomes a single space.
    private static string Fold(string text)
    {
        var line = new StringBuilder(text.Length);
        var space = false;
        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c))
            {
                space = line.Length > 0;
                continue;
            }

            if (space) line.Append(' ');
            space = false;
            line.Append(c);
        }

        return line.ToString();
    }

    private static void Add(List<GcRailSection> sections, GcRailSectionKind kind, string label, IEnumerable<GcListItemViewModel> rows)
    {
        // OrderBy is stable, so equal times keep the server's order.
        var ordered = rows.OrderBy(r => r.LastActivity is null).ThenByDescending(r => r.LastActivity ?? DateTimeOffset.MinValue).ToArray();
        if (ordered.Length > 0) sections.Add(new GcRailSection(kind, label, ordered));
    }
}
