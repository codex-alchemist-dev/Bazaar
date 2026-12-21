using Avalonia.Controls;
using Avalonia.Headless.XUnit;

namespace Bazaar.Client.Focus.Avalonia.Tests;

/// <summary>The panes region follows whichever pane is showing, with no re-registration on a tab switch.</summary>
public sealed class PaneSelectableTests
{
    [AvaloniaFact]
    public void It_follows_the_pane_showing_in_the_tab_body()
    {
        var board = new HostPane(new FakeList(4));
        var vault = new HostPane(new FakeList(2));
        var body = new ContentControl { Content = board };
        var panes = new PaneSelectable(body);
        var map = new RegionMap();
        map.Register(FocusRegion.Panes, panes);
        map.Focus(FocusRegion.Panes);

        Assert.Equal(4, panes.Count);
        map.MoveSelection(1);
        map.MoveSelection(1);
        Assert.Equal(1, board.List.Selected);

        body.Content = vault;
        Assert.Equal(2, panes.Count);
        Assert.Equal(-1, panes.Selected);
        map.MoveSelection(1);
        Assert.Equal(0, vault.List.Selected);
        Assert.Equal(1, board.List.Selected);

        panes.Activate();
        Assert.Equal(1, vault.List.Activations);
    }

    [AvaloniaFact]
    public void A_pane_without_a_list_or_a_hidden_one_leaves_the_region_empty()
    {
        var hidden = new HostPane(new FakeList(3)) { IsVisible = false };
        var body = new ContentControl { Content = new StackPanel { Children = { new TextBlock(), hidden } } };
        var panes = new PaneSelectable(body);

        Assert.Equal(0, panes.Count);
        Assert.Equal(-1, panes.Selected);
        Assert.Null(panes.Current);
        panes.Select(0);
        panes.Activate();
        Assert.Equal(-1, hidden.List.Selected);
        Assert.Equal(0, hidden.List.Activations);

        hidden.IsVisible = true;
        Assert.Same(hidden.List, panes.Current);
    }

    [AvaloniaFact]
    public void Changed_fires_on_a_pane_switch_and_follows_the_current_list_only()
    {
        var first = new HostPane(new FakeList(2));
        var second = new HostPane(new FakeList(2));
        var body = new ContentControl { Content = first };
        var panes = new PaneSelectable(() => body);
        int changes = 0;
        panes.Changed += (_, _) => changes++;

        panes.Refresh();
        Assert.Equal(1, changes);
        first.List.Select(1);
        Assert.Equal(2, changes);

        body.Content = second;
        panes.Refresh();
        Assert.Equal(3, changes);
        first.List.Select(0);
        Assert.Equal(3, changes);
        second.List.Select(0);
        Assert.Equal(4, changes);
    }

    [AvaloniaFact]
    public void A_root_that_is_not_built_yet_is_an_empty_region()
    {
        Control? root = null;
        var panes = new PaneSelectable(() => root);
        Assert.Equal(0, panes.Count);
        root = new HostPane(new FakeList(1));
        Assert.Equal(1, panes.Count);
    }

    [AvaloniaFact]
    public void A_pane_key_goes_to_the_showing_pane_only_when_its_list_takes_keys()
    {
        var keyed = new KeyedList();
        var body = new ContentControl { Content = new KeyedHost(keyed) };
        var panes = new PaneSelectable(body);

        Assert.True(panes.TryHandleKey('+'));
        Assert.False(panes.TryHandleKey('*'));
        Assert.Equal(['+'], keyed.Keys);

        body.Content = new HostPane(new FakeList(2));
        Assert.False(panes.TryHandleKey('+'));
    }

    private sealed class KeyedHost(KeyedList list) : Border, ISelectableHost
    {
        public ISelectable? Selection => list;
    }

    private sealed class KeyedList : ISelectable, ISelectableKeys
    {
        public List<char> Keys { get; } = [];

        public int Count => 1;

        public int Selected => -1;

        public event EventHandler? Changed
        {
            add { }
            remove { }
        }

        public void Select(int index)
        {
        }

        public void Activate()
        {
        }

        public bool TryHandleKey(char key)
        {
            if (key != '+') return false;
            Keys.Add(key);
            return true;
        }
    }

    private sealed class HostPane(FakeList list) : Border, ISelectableHost
    {
        public FakeList List { get; } = list;

        public ISelectable? Selection => List;
    }

    private sealed class FakeList(int count) : ISelectable
    {
        public int Count { get; } = count;

        public int Selected { get; private set; } = -1;

        public int Activations { get; private set; }

        public event EventHandler? Changed;

        public void Select(int index)
        {
            Selected = index;
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public void Activate() => Activations++;
    }
}
