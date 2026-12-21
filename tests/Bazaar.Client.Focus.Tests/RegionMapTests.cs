namespace Bazaar.Client.Focus.Tests;

/// <summary>Region focus rules of doc 100 sections 2, 3.3 and 3.4.</summary>
public sealed class RegionMapTests
{
    [Fact]
    public void Nothing_is_active_at_start()
    {
        var map = new RegionMap();

        Assert.Null(map.Active);
        Assert.Equal([FocusRegion.Rail, FocusRegion.Chat, FocusRegion.Panes], RegionMap.Order);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    [InlineData(5)]
    public void First_region_motion_activates_chat_and_ignores_the_delta(int delta)
    {
        var map = new RegionMap();
        var raised = 0;
        map.ActiveChanged += (_, _) => raised++;

        map.MoveRegion(delta);

        Assert.Equal(FocusRegion.Chat, map.Active);
        Assert.Equal(1, raised);
    }

    [Fact]
    public void Region_motions_walk_rail_chat_panes_and_clamp_without_wrapping()
    {
        var map = new RegionMap();
        map.Focus(FocusRegion.Chat);

        map.MoveRegion(1);
        Assert.Equal(FocusRegion.Panes, map.Active);
        map.MoveRegion(1);
        Assert.Equal(FocusRegion.Panes, map.Active);
        map.MoveRegion(-1);
        Assert.Equal(FocusRegion.Chat, map.Active);
        map.MoveRegion(-1);
        Assert.Equal(FocusRegion.Rail, map.Active);
        map.MoveRegion(-1);
        Assert.Equal(FocusRegion.Rail, map.Active);
    }

    [Fact]
    public void A_count_moves_several_regions_and_clamps()
    {
        var map = new RegionMap();
        map.Focus(FocusRegion.Rail);

        map.MoveRegion(999);
        Assert.Equal(FocusRegion.Panes, map.Active);
        map.MoveRegion(int.MinValue);
        Assert.Equal(FocusRegion.Rail, map.Active);
    }

    [Fact]
    public void A_move_that_stays_put_raises_no_change()
    {
        var map = new RegionMap();
        map.Focus(FocusRegion.Panes);
        var raised = 0;
        map.ActiveChanged += (_, _) => raised++;

        map.MoveRegion(1);
        map.Focus(FocusRegion.Panes);

        Assert.Equal(0, raised);
    }

    [Fact]
    public void Selection_motions_with_no_active_region_activate_chat_and_select_nothing()
    {
        var map = new RegionMap();
        var chat = new FakeSelectable(5);
        map.Register(FocusRegion.Chat, chat);

        map.MoveSelection(1);
        Assert.Equal(FocusRegion.Chat, map.Active);
        Assert.Equal(-1, chat.Selected);

        map.Clear();
        map.SelectFirst();
        Assert.Equal(FocusRegion.Chat, map.Active);
        Assert.Equal(-1, chat.Selected);

        map.Clear();
        map.SelectLast();
        Assert.Equal(FocusRegion.Chat, map.Active);
        Assert.Equal(-1, chat.Selected);
    }

    [Fact]
    public void With_nothing_selected_down_selects_the_first_item_and_up_the_last()
    {
        var map = new RegionMap();
        var rail = new FakeSelectable(4);
        map.Register(FocusRegion.Rail, rail);
        map.Focus(FocusRegion.Rail);

        map.MoveSelection(1);
        Assert.Equal(0, rail.Selected);

        rail.Selected = -1;
        map.MoveSelection(-1);
        Assert.Equal(3, rail.Selected);

        rail.Selected = -1;
        map.MoveSelection(3);
        Assert.Equal(0, rail.Selected);
    }

    [Fact]
    public void Selection_moves_by_the_delta_and_clamps_at_both_ends()
    {
        var map = new RegionMap();
        var rail = new FakeSelectable(4) { Selected = 1 };
        map.Register(FocusRegion.Rail, rail);
        map.Focus(FocusRegion.Rail);

        map.MoveSelection(1);
        Assert.Equal(2, rail.Selected);
        map.MoveSelection(10);
        Assert.Equal(3, rail.Selected);
        map.MoveSelection(-2);
        Assert.Equal(1, rail.Selected);
        map.MoveSelection(-10);
        Assert.Equal(0, rail.Selected);
        map.MoveSelection(int.MaxValue);
        Assert.Equal(3, rail.Selected);
    }

    [Fact]
    public void A_move_past_the_end_does_not_reselect_the_same_item()
    {
        var map = new RegionMap();
        var rail = new FakeSelectable(2) { Selected = 1 };
        map.Register(FocusRegion.Rail, rail);
        map.Focus(FocusRegion.Rail);

        map.MoveSelection(1);
        map.SelectLast();

        Assert.Equal(0, rail.SelectCalls);
    }

    [Fact]
    public void First_and_last_select_the_ends_of_the_active_region()
    {
        var map = new RegionMap();
        var chat = new FakeSelectable(7) { Selected = 3 };
        map.Register(FocusRegion.Chat, chat);
        map.Focus(FocusRegion.Chat);

        map.SelectFirst();
        Assert.Equal(0, chat.Selected);
        map.SelectLast();
        Assert.Equal(6, chat.Selected);
    }

    [Fact]
    public void Selection_motions_in_an_empty_or_unregistered_region_do_nothing()
    {
        var map = new RegionMap();
        var empty = new FakeSelectable(0);
        map.Register(FocusRegion.Panes, empty);
        map.Focus(FocusRegion.Panes);

        map.MoveSelection(1);
        map.SelectFirst();
        map.SelectLast();
        Assert.Equal(0, empty.SelectCalls);

        map.Focus(FocusRegion.Rail);
        map.MoveSelection(1);
        Assert.Equal(FocusRegion.Rail, map.Active);
    }

    [Fact]
    public void Selection_motions_touch_only_the_active_region()
    {
        var map = new RegionMap();
        var rail = new FakeSelectable(3);
        var chat = new FakeSelectable(3);
        map.Register(FocusRegion.Rail, rail);
        map.Register(FocusRegion.Chat, chat);
        map.Focus(FocusRegion.Chat);

        map.MoveSelection(2);

        Assert.Equal(-1, rail.Selected);
        Assert.Equal(0, chat.Selected);
    }

    [Fact]
    public void Activate_runs_the_selectable_then_raises_activated_with_the_region()
    {
        var map = new RegionMap();
        var rail = new FakeSelectable(3) { Selected = 2 };
        map.Register(FocusRegion.Rail, rail);
        map.Focus(FocusRegion.Rail);
        var order = new List<string>();
        rail.OnActivate = () => order.Add("selectable");
        FocusRegion? raised = null;
        map.Activated += (_, region) =>
        {
            order.Add("event");
            raised = region;
        };

        map.Activate();

        Assert.Equal(["selectable", "event"], order);
        Assert.Equal(FocusRegion.Rail, raised);
        Assert.Equal(FocusRegion.Rail, map.Active);
    }

    [Fact]
    public void Activate_with_no_active_region_does_nothing()
    {
        var map = new RegionMap();
        var chat = new FakeSelectable(3) { Selected = 0 };
        map.Register(FocusRegion.Chat, chat);
        var raised = 0;
        map.Activated += (_, _) => raised++;

        map.Activate();

        Assert.Equal(0, raised);
        Assert.Equal(0, chat.ActivateCalls);
        Assert.Null(map.Active);
    }

    [Theory]
    [InlineData(3, -1)]
    [InlineData(0, -1)]
    [InlineData(2, 5)]
    public void Activate_with_nothing_selected_does_nothing(int count, int selected)
    {
        var map = new RegionMap();
        var rail = new FakeSelectable(count) { Selected = selected };
        map.Register(FocusRegion.Rail, rail);
        map.Focus(FocusRegion.Rail);
        var raised = 0;
        map.Activated += (_, _) => raised++;

        map.Activate();

        Assert.Equal(0, raised);
        Assert.Equal(0, rail.ActivateCalls);
        Assert.Equal(FocusRegion.Rail, map.Active);
    }

    [Fact]
    public void Activate_in_a_region_without_a_selectable_still_raises_activated()
    {
        var map = new RegionMap();
        map.Focus(FocusRegion.Panes);
        FocusRegion? raised = null;
        map.Activated += (_, region) => raised = region;

        map.Activate();

        Assert.Equal(FocusRegion.Panes, raised);
    }

    [Fact]
    public void Clear_returns_to_nothing_focused()
    {
        var map = new RegionMap();
        map.Focus(FocusRegion.Rail);
        var raised = 0;
        map.ActiveChanged += (_, _) => raised++;

        map.Clear();
        map.Clear();

        Assert.Null(map.Active);
        Assert.Equal(1, raised);
    }

    [Fact]
    public void Register_replaces_and_unregister_removes()
    {
        var map = new RegionMap();
        var first = new FakeSelectable(1);
        var second = new FakeSelectable(1);

        map.Register(FocusRegion.Chat, first);
        map.Register(FocusRegion.Chat, second);
        Assert.Same(second, map.SelectableOf(FocusRegion.Chat));

        map.Unregister(FocusRegion.Chat);
        Assert.Null(map.SelectableOf(FocusRegion.Chat));
        Assert.Throws<ArgumentNullException>(() => map.Register(FocusRegion.Rail, null!));
    }

    [Fact]
    public void Visible_region_changes_never_alter_the_active_region()
    {
        var map = new RegionMap();
        var raised = 0;
        map.ActiveChanged += (_, _) => raised++;

        map.SetVisibleRegions([FocusRegion.Chat]);
        Assert.Null(map.Active);

        map.Focus(FocusRegion.Panes);
        raised = 0;
        map.SetVisibleRegions([FocusRegion.Rail]);
        Assert.Equal(FocusRegion.Panes, map.Active);
        map.SetVisibleRegions(RegionMap.Order);
        Assert.Equal(FocusRegion.Panes, map.Active);
        Assert.Equal(0, raised);
    }

    [Fact]
    public void Compact_layout_region_motions_still_walk_the_logical_order()
    {
        var map = new RegionMap();
        map.SetVisibleRegions([FocusRegion.Chat]);
        map.Focus(FocusRegion.Chat);

        map.MoveRegion(-1);
        Assert.Equal(FocusRegion.Rail, map.Active);
        map.MoveRegion(2);
        Assert.Equal(FocusRegion.Panes, map.Active);
    }

    [Fact]
    public void Visible_regions_keep_the_logical_order_and_drop_duplicates()
    {
        var map = new RegionMap();
        Assert.Equal(RegionMap.Order, map.VisibleRegions);

        map.SetVisibleRegions([FocusRegion.Panes, FocusRegion.Rail, FocusRegion.Panes]);

        Assert.Equal([FocusRegion.Rail, FocusRegion.Panes], map.VisibleRegions);
        Assert.True(map.IsVisible(FocusRegion.Rail));
        Assert.False(map.IsVisible(FocusRegion.Chat));
    }

    private sealed class FakeSelectable(int count) : ISelectable
    {
        public int Count { get; set; } = count;

        public int Selected { get; set; } = -1;

        public int SelectCalls { get; private set; }

        public int ActivateCalls { get; private set; }

        public Action? OnActivate { get; set; }

        public event EventHandler? Changed;

        public void Select(int index)
        {
            Assert.InRange(index, 0, Count - 1);
            SelectCalls++;
            Selected = index;
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public void Activate()
        {
            ActivateCalls++;
            OnActivate?.Invoke();
        }
    }
}
