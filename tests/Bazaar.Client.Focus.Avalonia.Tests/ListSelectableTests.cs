using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;

namespace Bazaar.Client.Focus.Avalonia.Tests;

/// <summary>The ListBox adapter: the region map's motions drive a real list.</summary>
public sealed class ListSelectableTests
{
    [AvaloniaFact]
    public void Region_motions_drive_the_list_box()
    {
        var shell = new MockShell(railRows: 5);
        shell.Window.Show();
        using var rail = new ListSelectable(shell.Rail);
        var map = new RegionMap();
        map.Register(FocusRegion.Rail, rail);
        map.Focus(FocusRegion.Rail);

        Assert.Equal(5, rail.Count);
        Assert.Equal(-1, rail.Selected);
        map.MoveSelection(1);
        Assert.Equal(0, shell.Rail.SelectedIndex);
        map.MoveSelection(2);
        Assert.Equal(2, shell.Rail.SelectedIndex);
        map.SelectLast();
        Assert.Equal(4, shell.Rail.SelectedIndex);
        map.MoveSelection(1);
        Assert.Equal(4, shell.Rail.SelectedIndex);
        map.SelectFirst();
        Assert.Equal(0, rail.Selected);
        shell.Window.Close();
    }

    [AvaloniaFact]
    public void Activate_runs_the_callback_and_the_event_with_the_selected_row()
    {
        var shell = new MockShell(railRows: 3);
        shell.Window.Show();
        var calls = new List<string>();
        using var rail = new ListSelectable(shell.Rail, i => calls.Add($"callback {i}"));
        rail.Activated += (_, i) => calls.Add($"event {i}");

        rail.Activate();
        Assert.Empty(calls);

        rail.Select(1);
        var map = new RegionMap();
        map.Register(FocusRegion.Rail, rail);
        map.Focus(FocusRegion.Rail);
        FocusRegion? activated = null;
        map.Activated += (_, region) => activated = region;
        map.Activate();

        Assert.Equal(["callback 1", "event 1"], calls);
        Assert.Equal(FocusRegion.Rail, activated);
        shell.Window.Close();
    }

    [AvaloniaFact]
    public void Changed_is_raised_for_selection_and_item_changes_until_disposed()
    {
        var list = new ListBox();
        list.Items.Add("a");
        var rail = new ListSelectable(list);
        var raised = 0;
        rail.Changed += (_, _) => raised++;

        list.SelectedIndex = 0;
        Assert.Equal(1, raised);
        list.Items.Add("b");
        Assert.Equal(2, raised);
        Assert.Equal(2, rail.Count);

        rail.Dispose();
        list.SelectedIndex = 1;
        Assert.Equal(2, raised);
    }

    [AvaloniaFact]
    public void Select_scrolls_the_row_into_view()
    {
        var window = new Window { Width = 300, Height = 200 };
        var list = new ListBox { ItemsSource = Enumerable.Range(0, 200).Select(i => $"Row {i}").ToArray() };
        window.Content = list;
        window.Show();
        var rail = new ListSelectable(list);

        rail.Select(150);
        window.UpdateLayout();

        var row = list.ContainerFromIndex(150);
        Assert.NotNull(row);
        Assert.True(row.IsEffectivelyVisible);
        var top = row.TranslatePoint(default, list)!.Value.Y;
        Assert.InRange(top, -1, list.Bounds.Height);
        Assert.Contains(list.GetVisualDescendants().OfType<ListBoxItem>(), i => ReferenceEquals(i, row));
        window.Close();
    }

    [AvaloniaFact]
    public void Select_rejects_an_index_outside_the_list()
    {
        var list = new ListBox();
        list.Items.Add("a");
        var rail = new ListSelectable(list);

        Assert.Throws<ArgumentOutOfRangeException>(() => rail.Select(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => rail.Select(1));
    }
}
