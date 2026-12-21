using Bazaar.Client.Focus;
using Bazaar.Contracts.Wire;

namespace Bazaar.Client.Gc.Tests;

/// <summary>The rail's keyboard selection (doc 100 sections 3.3 and 3.5), driven as the region map drives it.</summary>
public sealed class GcRailSelectionTests
{
    private static (GcListViewModel List, List<Guid> Opened) Rail()
    {
        var opened = new List<Guid>();
        var list = RailFixture.Model(gc => { opened.Add(gc); return new FakeChatViewModel(); });
        return (list, opened);
    }

    [Fact]
    public void Rows_run_in_the_order_the_rail_shows_them()
    {
        var (list, _) = Rail();

        Assert.Equal(10, list.Selection.Count);
        Assert.Equal(list.Sections.SelectMany(s => s.Items), list.Rows);
        Assert.Equal(RailFixture.Launch, list.Rows[0].GcId);
        Assert.Equal(-1, list.Selection.Selected);
    }

    [Fact]
    public void Selecting_moves_the_highlight_and_only_activate_opens_the_chat()
    {
        var (list, opened) = Rail();
        var changes = 0;
        list.Selection.Changed += (_, _) => changes++;

        list.Selection.Select(2);

        Assert.Equal(2, list.Selection.Selected);
        Assert.Equal(list.Rows[2], list.Selection.SelectedRow);
        Assert.Empty(opened);
        Assert.Equal(1, changes);

        list.Selection.Activate();

        Assert.Equal([list.Rows[2].GcId], opened);
        Assert.Equal(list.Rows[2].GcId, list.CurrentGcId);
        Assert.NotNull(list.CurrentChat);
    }

    [Fact]
    public void Activate_with_nothing_selected_opens_nothing()
    {
        var (list, opened) = Rail();

        list.Selection.Activate();

        Assert.Empty(opened);
    }

    [Fact]
    public void Selecting_outside_the_rows_throws()
    {
        var (list, _) = Rail();

        Assert.Throws<ArgumentOutOfRangeException>(() => list.Selection.Select(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => list.Selection.Select(10));
    }

    [Fact]
    public void The_selection_follows_the_opened_chat()
    {
        var (list, _) = Rail();

        Assert.True(list.Choose(RailFixture.Ops));

        Assert.Equal(list.Selection.IndexOf(RailFixture.Ops), list.Selection.Selected);
        Assert.Equal(RailFixture.Ops, list.Selection.SelectedRow?.GcId);
    }

    [Fact]
    public void A_chat_that_could_not_open_leaves_the_selection_alone()
    {
        var list = RailFixture.Model(_ => null);
        list.Selection.Select(1);

        Assert.False(list.Choose(RailFixture.Ops));

        Assert.Equal(1, list.Selection.Selected);
        Assert.Equal(GcListViewModel.StatusOpenFailed, list.Status);
    }

    [Fact]
    public void Replacing_the_rows_keeps_the_selected_chat()
    {
        var (list, _) = Rail();
        list.Selection.Select(list.Selection.IndexOf(RailFixture.Review));
        var changes = 0;
        list.Selection.Changed += (_, _) => changes++;

        // Review moves up: it becomes the most recent group.
        var rows = RailFixture.Rows().Select(r => r.GcId == RailFixture.Review ? r with { LastActivity = RailFixture.Now } : r).ToList();
        list.ApplyRows(rows, null);

        Assert.Equal(RailFixture.Review, list.Selection.SelectedRow?.GcId);
        Assert.Equal(1, changes);
    }

    [Fact]
    public void Replacing_the_rows_without_the_selected_chat_falls_back_to_the_open_one_or_none()
    {
        var (list, _) = Rail();
        list.Choose(RailFixture.Mira);
        list.Selection.Select(list.Selection.IndexOf(RailFixture.Ops));

        list.ApplyRows(RailFixture.Rows().Where(r => r.GcId != RailFixture.Ops), null);
        Assert.Equal(RailFixture.Mira, list.Selection.SelectedRow?.GcId);

        list.ApplyRows(RailFixture.Rows().Where(r => r.GcId != RailFixture.Mira && r.GcId != RailFixture.Ops), null);
        Assert.Equal(-1, list.Selection.Selected);
    }

    [Fact]
    public void A_chat_running_at_start_selects_its_row_once_the_list_arrives()
    {
        var running = new FakeChatViewModel();
        var list = new GcListViewModel(_ => null, _ => null, running, RailFixture.General);

        list.ApplyRows(RailFixture.Rows(), null);

        Assert.Equal(RailFixture.General, list.Selection.SelectedRow?.GcId);
    }

    [Fact]
    public void Setting_the_same_chat_again_without_an_id_keeps_its_row()
    {
        var (list, _) = Rail();
        list.Choose(RailFixture.Mira);
        var chat = list.CurrentChat;

        list.SetCurrentChat(chat);

        Assert.Equal(RailFixture.Mira, list.CurrentGcId);
        list.SetCurrentChat(null);
        Assert.Null(list.CurrentGcId);
    }

    [Fact]
    public void The_region_map_drives_the_rail_with_motions_and_enter()
    {
        var (list, opened) = Rail();
        var regions = new RegionMap();
        regions.Register(FocusRegion.Rail, list.Selection);
        regions.Focus(FocusRegion.Rail);

        regions.MoveSelection(1);
        Assert.Equal(0, list.Selection.Selected);
        regions.MoveSelection(2);
        Assert.Equal(2, list.Selection.Selected);
        regions.SelectLast();
        Assert.Equal(9, list.Selection.Selected);
        regions.SelectFirst();
        Assert.Equal(0, list.Selection.Selected);

        // 3ngc: the third row, opened.
        list.Selection.Select(2);
        regions.Activate();

        Assert.Equal([list.Rows[2].GcId], opened);
    }

    [Fact]
    public void Rows_from_the_server_fill_the_rail_too()
    {
        var list = new GcListViewModel(_ => null, _ => null);
        var changed = 0;
        list.RowsChanged += (_, _) => changed++;

        list.Apply(new GcListReply([new GcListItem(RailFixture.General, "general", "general", 3, 4, RailFixture.Now)], false, null));

        Assert.Single(list.Rows);
        Assert.Single(list.Sections);
        Assert.Equal(1, list.Selection.Count);
        Assert.Equal(1, changed);
    }

    [Fact]
    public void The_heading_defaults_to_chats_and_follows_the_company_name()
    {
        var list = new GcListViewModel(_ => null, _ => null);
        var names = new List<string?>();
        list.PropertyChanged += (_, e) => names.Add(e.PropertyName);

        Assert.Equal(GcListViewModel.DefaultHeading, list.Heading);
        list.Heading = "Codex Alchemist";
        list.Heading = "  ";

        Assert.Equal(GcListViewModel.DefaultHeading, list.Heading);
        Assert.Equal([nameof(GcListViewModel.Heading), nameof(GcListViewModel.Heading)], names);
    }

    [Fact]
    public void Activating_the_chat_that_is_already_open_does_not_reopen_it()
    {
        var (list, opened) = Rail();
        list.Choose(RailFixture.Mira);
        opened.Clear();

        list.Selection.Activate();

        Assert.Empty(opened);
        Assert.Equal(RailFixture.Mira, list.CurrentGcId);
    }

    [Fact]
    public void A_chat_that_opens_clears_an_earlier_could_not_open_line()
    {
        var fail = true;
        var list = RailFixture.Model(_ => fail ? null : new FakeChatViewModel());
        list.Choose(RailFixture.Ops);
        Assert.Equal(GcListViewModel.StatusOpenFailed, list.Status);

        fail = false;
        list.Choose(RailFixture.General);

        Assert.Equal(string.Empty, list.Status);
    }

    [Fact]
    public void Without_a_default_the_first_chat_opened_is_the_rails_first_row()
    {
        var (list, opened) = Rail();

        Assert.True(list.OpenInitial());

        Assert.Equal([RailFixture.Launch], opened);
        Assert.Equal(0, list.Selection.Selected);
    }
}
