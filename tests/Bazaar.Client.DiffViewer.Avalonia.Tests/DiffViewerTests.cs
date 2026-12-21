using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Bazaar.Client.DiffViewer.Avalonia.Tests;

public sealed class DiffViewerTests
{
    private static void Pump(Window window)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }

    private static Window Show(Control view)
    {
        var window = new Window { Width = 900, Height = 700, Content = view };
        window.Show();
        Pump(window);
        return window;
    }

    private static T Find<T>(Window window, string name)
        where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    [Fact]
    public void A_three_way_row_reads_field_base_theirs_ours_in_that_order()
    {
        var row = DiffRow.ThreeWay("r1", "title", "A", "B", null, marker: "Stale");

        Assert.Equal("title, base A, theirs B, ours (absent), stale", row.AccessibleName);
        Assert.Equal(["Base", "Theirs", "Ours"], row.Cells.Select(c => c.Label));
    }

    [Fact]
    public void An_empty_value_and_an_absent_value_read_differently()
    {
        Assert.Equal("(empty)", new DiffCell("Ours", string.Empty).Display);
        Assert.Equal("(absent)", new DiffCell("Ours", null).Display);
    }

    [AvaloniaFact]
    public void A_conflict_shows_three_labelled_values_and_a_clean_field_shows_one()
    {
        var window = Show(DiffViewerView.Create([DiffRow.ThreeWay("c", "title", "A", "B", "C"), DiffRow.Resolved("k", "status", "done")]));

        Assert.Equal("A", Find<TextBlock>(window, "Cell_c_Base").Text);
        Assert.Equal("B", Find<TextBlock>(window, "Cell_c_Theirs").Text);
        Assert.Equal("C", Find<TextBlock>(window, "Cell_c_Ours").Text);
        Assert.Equal("done", Find<TextBlock>(window, "Cell_k_Value").Text);
        Assert.Single(Find<Grid>(window, "DiffCells_k").Children);
        Assert.Equal(3, Find<Grid>(window, "DiffCells_c").Children.Count);
    }

    [AvaloniaFact]
    public void Rows_and_values_carry_accessible_names()
    {
        var window = Show(DiffViewerView.Create([DiffRow.ThreeWay("c", "title", "A", "B", "C")]));

        Assert.Equal("title, base A, theirs B, ours C", AutomationProperties.GetName(Find<Border>(window, "DiffRow_c")));
        Assert.Equal("title, theirs: B", AutomationProperties.GetName(Find<TextBlock>(window, "Cell_c_Theirs")));
    }

    [AvaloniaFact]
    public async Task Pressing_an_action_calls_only_its_own_callback()
    {
        var calls = new List<string>();
        var rows = new[]
        {
            DiffRow.TwoWay("a", "f1", "x", "y", [new DiffAction("Take", "Take new", () => { calls.Add("a"); return Task.CompletedTask; })]),
            DiffRow.TwoWay("b", "f2", "x", "y", [new DiffAction("Take", "Take new", () => { calls.Add("b"); return Task.CompletedTask; })]),
        };
        var window = Show(DiffViewerView.Create(rows));

        Find<Button>(window, "Take_b").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Task.Yield();

        Assert.Equal(["b"], calls);
    }

    [AvaloniaFact]
    public async Task A_typed_value_goes_to_the_manual_callback()
    {
        string? received = null;
        var row = DiffRow.ThreeWay("m", "title", "A", "B", "C", manual: new DiffManualEntry("Value", v => { received = v; return Task.CompletedTask; }));
        var window = Show(DiffViewerView.Create([row]));

        Find<TextBox>(window, "Manual_m").Text = "mine";
        Find<Button>(window, "UseManual_m").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Task.Yield();

        Assert.Equal("mine", received);
    }

    [AvaloniaFact]
    public void A_marker_is_shown_as_a_word()
    {
        var window = Show(DiffViewerView.Create([DiffRow.ThreeWay("c", "title", "A", "B", "C", marker: "Stale: ours changed")]));

        Assert.Equal("Stale: ours changed", Find<TextBlock>(window, "DiffMarker").Text);
    }

    [AvaloniaFact]
    public void Rows_are_raised_cards_that_follow_a_theme_change()
    {
        const string key = "Bazaar.brush.color.surface.raised";
        var first = new global::Avalonia.Media.SolidColorBrush(global::Avalonia.Media.Color.Parse("#102030"));
        global::Avalonia.Application.Current!.Resources[key] = first;
        try
        {
            var window = Show(DiffViewerView.Create([DiffRow.ThreeWay("c", "title", "A", "B", "C")]));
            var row = Find<Border>(window, "DiffRow_c");
            Assert.Same(first, row.Background);

            var next = new global::Avalonia.Media.SolidColorBrush(global::Avalonia.Media.Color.Parse("#304050"));
            global::Avalonia.Application.Current.Resources[key] = next;
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Same(next, row.Background);
        }
        finally
        {
            global::Avalonia.Application.Current!.Resources.Remove(key);
        }
    }
}
