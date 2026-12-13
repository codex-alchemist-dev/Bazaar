using System.Globalization;

namespace Bazaar.Client.Gc.Tests;

/// <summary>
/// A realistic rail for the headless tests and frames: ten chats mixing DMs with agents (Charles, Mira, Juno), DMs with people and
/// groups; some unread, one mention, a pinned section, agents working, idle and waiting on you.
/// </summary>
internal static class RailFixture
{
    public static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-13T15:30:00+00:00", CultureInfo.InvariantCulture);

    public static readonly Guid Launch = Id(1);
    public static readonly Guid Charles = Id(2);
    public static readonly Guid Mira = Id(3);
    public static readonly Guid Owner = Id(4);
    public static readonly Guid Juno = Id(5);
    public static readonly Guid Ada = Id(6);
    public static readonly Guid General = Id(7);
    public static readonly Guid Review = Id(8);
    public static readonly Guid Design = Id(9);
    public static readonly Guid Ops = Id(10);

    public static IReadOnlyList<GcListItemViewModel> Rows() =>
    [
        Group(Launch, "Launch room", 6, 3, Minutes(4), new("Charles", "Staging deploy is green, waiting on your approval to ship"), pinned: true),
        Dm(Charles, "Charles", 0, true, GcAgentState.WaitingOnYou, 2, Minutes(3), new("Charles", "Can you approve the staging deploy? The migration ran clean."), mentions: 1),
        Dm(Mira, "Mira", 2, true, GcAgentState.Working, 0, Minutes(18), new("Mira", "Pushed the rail fixes, running the headless frames now")),
        Dm(Owner, "Sam Okafor", 5, false, null, 0, Hours(5), new("You", "Thanks, that reads much better")),
        Dm(Juno, "Juno", 9, true, GcAgentState.Idle, 0, Days(1), new("Juno", "Weekly usage report is in the Vault")),
        Dm(Ada, "Ada Lovelace", 4, false, null, 0, Days(3), new("Ada Lovelace", "Lunch on Thursday?")),
        Group(General, "general", 12, 7, Minutes(9), new("Mira", "Standup notes are up, two items need you")),
        Group(Review, "PR review", 4, 0, Hours(2), new("Charles", "Approved #2817 with two nits")),
        Group(Design, "Design crit", 5, 0, Days(2), new("Sam Okafor", "Paper theme looks right now")),
        Group(Ops, "Ops alerts", 3, 128, Minutes(41), new("Juno", "Disk on build-2 is above 90 percent")),
    ];

    public static GcListViewModel Model(Func<Guid, Chat.Abstractions.IChatViewModel?>? open = null)
    {
        var list = new GcListViewModel(open ?? (_ => new FakeChatViewModel()), _ => null) { Heading = "Codex Alchemist" };
        list.ApplyRows(Rows(), null);
        return list;
    }

    // The peer's principal id is its own (person n gets id 20 + n), so its hue is the one the chat and the board draw for them.
    private static GcListItemViewModel Dm(Guid id, string name, int person, bool agent, GcAgentState? state, int unread, DateTimeOffset last, GcLastMessage message, int mentions = 0) =>
        new(id, name, "dm", true, "DM", 2, unread, last, false)
        {
            Peer = new GcRailMember(Id(20 + person), name, agent),
            AgentState = state,
            LastMessage = message,
            MentionCount = mentions,
        };

    private static GcListItemViewModel Group(Guid id, string title, int members, int unread, DateTimeOffset last, GcLastMessage message, bool pinned = false) =>
        new(id, title, "general", false, "group", members, unread, last, false) { LastMessage = message, IsPinned = pinned };

    private static DateTimeOffset Minutes(int n) => Now.AddMinutes(-n);

    private static DateTimeOffset Hours(int n) => Now.AddHours(-n);

    private static DateTimeOffset Days(int n) => Now.AddDays(-n);

    private static Guid Id(int n) => Guid.Parse("0196a6f0-0000-7000-8000-0000000005" + n.ToString("00", CultureInfo.InvariantCulture));
}
