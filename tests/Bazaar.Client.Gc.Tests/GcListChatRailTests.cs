using Bazaar.Contracts.Wire;

namespace Bazaar.Client.Gc.Tests;

/// <summary>
/// The GC list as the rail commands read it (doc 100 section 3.5): a row opens by index, topgc finds the newest, unread the first unread.
/// Indexes count the rail's rows as it shows them, the same order the rail's selection moves over.
/// </summary>
public sealed class GcListChatRailTests
{
    private static readonly Guid _a = Guid.Parse("0196a6f0-0000-7000-8000-000000000301");
    private static readonly Guid _b = Guid.Parse("0196a6f0-0000-7000-8000-000000000302");
    private static readonly Guid _c = Guid.Parse("0196a6f0-0000-7000-8000-000000000303");
    private static readonly Guid _dm = Guid.Parse("0196a6f0-0000-7000-8000-000000000304");
    private static readonly DateTimeOffset _noon = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private static (GcListViewModel List, List<Guid> Opened) List(Func<Guid, long?> lastRead)
    {
        var opened = new List<Guid>();
        var list = new GcListViewModel(gc => { opened.Add(gc); return new FakeChatViewModel(); }, lastRead);
        // The server's order; the rail shows the groups most recently active first: release, general, design.
        list.Apply(new GcListReply(
            [
                new GcListItem(_a, "general", "general", 3, 10, _noon.AddHours(-2)),
                new GcListItem(_b, "release", "general", 3, 20, _noon),
                new GcListItem(_c, "design", "general", 3, 30, null),
            ],
            false,
            null));
        return (list, opened);
    }

    [Fact]
    public void A_row_opens_by_its_place_in_the_rail_and_one_out_of_range_does_not()
    {
        var (list, opened) = List(_ => null);
        var rail = new GcListChatRail(list);

        Assert.Equal(3, rail.Count);
        Assert.True(rail.Open(0));
        Assert.True(rail.Open(2));
        Assert.False(rail.Open(3));
        Assert.False(rail.Open(-1));
        Assert.Equal([_b, _c], opened);
    }

    [Fact]
    public void The_newest_chat_is_the_one_with_the_latest_activity_and_unread_is_the_first_past_its_cursor()
    {
        var (list, _) = List(gc => gc == _c ? 25 : gc == _a ? 10 : null);
        var rail = new GcListChatRail(list);

        Assert.Equal(_b, list.Rows[rail.MostRecentIndex()].GcId);
        Assert.Equal(_c, list.Rows[rail.FirstUnreadIndex()].GcId);
    }

    [Fact]
    public void An_index_names_the_same_row_the_rail_selection_does_when_sections_reorder_the_list()
    {
        // The server lists the group first; the rail shows the direct message first (doc 100 section 4, Rail).
        var opened = new List<Guid>();
        var list = new GcListViewModel(gc => { opened.Add(gc); return new FakeChatViewModel(); }, gc => gc == _dm ? 1 : 10);
        list.Apply(new GcListReply(
            [
                new GcListItem(_a, "general", "general", 3, 10, _noon),
                new GcListItem(_dm, "Ada", GcListItemViewModel.DirectMessageKind, 2, 4, _noon.AddHours(-1)),
            ],
            false,
            null));
        var rail = new GcListChatRail(list);

        var unread = rail.FirstUnreadIndex();
        Assert.Equal(0, unread);
        list.Selection.Select(unread);
        Assert.Equal(_dm, list.Selection.SelectedRow?.GcId);
        Assert.Equal(1, rail.MostRecentIndex());
        Assert.True(rail.Open(rail.MostRecentIndex()));
        Assert.Equal([_a], opened);
    }

    [Fact]
    public void With_no_activity_and_nothing_unread_both_say_none()
    {
        var list = new GcListViewModel(_ => new FakeChatViewModel(), _ => null);
        list.Apply(new GcListReply([new GcListItem(_a, "general", "general", 3, 10, null)], false, null));
        var rail = new GcListChatRail(list);

        Assert.Equal(-1, rail.MostRecentIndex());
        Assert.Equal(-1, rail.FirstUnreadIndex());
    }
}
