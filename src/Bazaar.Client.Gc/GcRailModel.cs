using Bazaar.Client.Abstractions;

namespace Bazaar.Client.Gc;

/// <summary>What an agent member of a chat is doing, shown as a dot on the rail row's avatar (doc 100 section 4, Rail).</summary>
public enum GcAgentState
{
    /// <summary>The agent is working on something.</summary>
    Working,

    /// <summary>The agent has nothing in hand.</summary>
    Idle,

    /// <summary>The agent is blocked on the signed-in person (an approval, an answer).</summary>
    WaitingOnYou,
}

/// <summary>Which unread pill a rail row shows (doc 100 section 4; doc 101 section 1.1: the accent belongs to you).</summary>
public enum GcUnreadPill
{
    /// <summary>Nothing unread, or the count is unknown: no pill.</summary>
    None,

    /// <summary>Unread messages that do not name the person: a neutral pill.</summary>
    Plain,

    /// <summary>Unread messages that mention the person: the accent pill.</summary>
    Mention,
}

/// <summary>The sections of the rail, in the order they show.</summary>
public enum GcRailSectionKind
{
    /// <summary>Chats the person pinned, DMs and groups alike.</summary>
    Pinned,

    /// <summary>Two-member chats that are not pinned.</summary>
    DirectMessages,

    /// <summary>Every other chat that is not pinned.</summary>
    Groups,
}

/// <summary>The other member of a direct message, for the row's avatar.</summary>
/// <param name="PrincipalId">Their principal id; their hue comes from it.</param>
/// <param name="DisplayName">Their display name; the avatar shows its initials and uses it as its accessible name.</param>
/// <param name="IsAgent">True for an agent, whose avatar is a rounded square.</param>
public sealed record GcRailMember(Guid PrincipalId, string DisplayName, bool IsAgent)
{
    /// <summary>Their index in the hue family (the avatar ring): the one hue the chat and the board draw for them (<see cref="MemberHue"/>).</summary>
    public int HueIndex => MemberHue.IndexOf(PrincipalId);
}

/// <summary>The last message of a chat, for the row's preview line.</summary>
/// <param name="Author">The author's display name, or "You".</param>
/// <param name="Text">The message text; line breaks are folded into spaces for the one-line preview.</param>
public sealed record GcLastMessage(string Author, string Text);

/// <summary>One section of the rail: its kind, its sentence-case label and its rows in display order. Only non-empty sections exist.</summary>
public sealed record GcRailSection(GcRailSectionKind Kind, string Label, IReadOnlyList<GcListItemViewModel> Items);
