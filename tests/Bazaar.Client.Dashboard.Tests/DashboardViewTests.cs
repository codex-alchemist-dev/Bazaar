using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Bazaar.Client.Motion;
using Bazaar.Client.Motion.Avalonia;

namespace Bazaar.Client.Dashboard.Tests;

/// <summary>The dashboard view: the queue in members' hues, empty states, the settle-in moment and the keyboard list.</summary>
[Collection(SettleGroup.Name)]
public class DashboardViewTests
{
    private static (Window Window, DashboardView View) Show(DashboardPaneViewModel pane, MotionLevel level = MotionLevel.Subtle, ManualDriver? driver = null)
    {
        var motion = new MotionSettings(MotionPlatform.Desktop) { Setting = level };
        var view = new DashboardView(pane, new Samples.FixedTime(Samples.Now), motion, driver is null ? null : _ => driver);
        var window = new Window { Width = 1000, Height = 950, Content = new ScrollViewer { Content = view } };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return (window, view);
    }

    [AvaloniaFact]
    public void The_queue_names_each_actor_in_their_hue()
    {
        QueueSettle.Reset();
        using var theme = new BundledTheme("void");
        var (window, view) = Show(Samples.Pane(Samples.Full), MotionLevel.Reduced);

        var first = view.QueueRows[0];
        var name = Assert.IsType<Run>(first.TitleText.Inlines![0]);
        Assert.Equal("Grace", name.Text);
        Assert.Equal(theme.Colour("color.hue.2"), Assert.IsType<SolidColorBrush>(name.Foreground).Color);
        Assert.Equal(" needs your decision on the release codename", ((Run)first.TitleText.Inlines[1]).Text);
        // The rest of the sentence keeps the row's own text colour; only the name takes the hue.
        Assert.Equal(theme.Colour("color.text.primary"), Assert.IsType<SolidColorBrush>(((Run)first.TitleText.Inlines[1]).Foreground).Color);
        var texts = first.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToArray();
        Assert.Contains("2 h", texts);
        Assert.Contains("council", texts);
        window.Close();
    }

    [AvaloniaFact]
    public void An_empty_dashboard_says_nothing_is_waiting_and_gives_the_next_key()
    {
        QueueSettle.Reset();
        var (window, view) = Show(Samples.Pane(Samples.Empty));

        var texts = view.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToArray();
        Assert.Contains(DashboardView.QueueEmpty, texts);
        Assert.Contains("topgc", texts);
        Assert.Empty(view.QueueRows);
        Assert.Equal(0, view.Selection.Count);
        Assert.False(view.SettlePlayed);
        window.Close();
    }

    [AvaloniaFact]
    public void Under_reduced_motion_the_rows_show_in_place_at_once()
    {
        QueueSettle.Reset();
        var driver = new ManualDriver();
        var (window, view) = Show(Samples.Pane(Samples.Full), MotionLevel.Reduced, driver);

        Assert.False(view.SettlePlayed);
        Assert.Equal(0, driver.Pending);
        Assert.All(view.QueueRows, row =>
        {
            Assert.Equal(1, row.Opacity);
            Assert.Null(row.RenderTransform);
        });
        window.Close();
    }

    [AvaloniaFact]
    public void The_queue_settles_in_once_with_a_short_stagger_and_ends_at_rest()
    {
        QueueSettle.Reset();
        var driver = new ManualDriver();
        var (window, view) = Show(Samples.Pane(Samples.Full), MotionLevel.Subtle, driver);

        Assert.True(view.SettlePlayed);
        Assert.All(view.QueueRows, row => Assert.Equal(0, row.Opacity));
        driver.Tick(TimeSpan.Zero);
        driver.Tick(MotionTokens.Default.SubtleDuration / 2);
        var rows = view.QueueRows;
        Assert.True(rows[0].Opacity > rows[1].Opacity, "the first row leads");
        Assert.True(((TranslateTransform)rows[1].RenderTransform!).Y is > 0 and <= QueueSettle.Distance);
        driver.Tick(QueueSettle.Total(rows.Count, MotionTokens.Default.SubtleDuration));
        Assert.Equal(0, driver.Pending);
        Assert.All(rows, row =>
        {
            Assert.Equal(1, row.Opacity);
            Assert.Null(row.RenderTransform);
        });

        // A second dashboard in the same run does not settle again: nothing else moves.
        var (second, again) = Show(Samples.Pane(Samples.Full), MotionLevel.Subtle, driver);
        Assert.False(again.SettlePlayed);
        Assert.All(again.QueueRows, row => Assert.Equal(1, row.Opacity));
        second.Close();
        window.Close();
    }

    [AvaloniaFact]
    public void Leaving_the_window_mid_settle_puts_every_row_in_place()
    {
        QueueSettle.Reset();
        var driver = new ManualDriver();
        var (window, view) = Show(Samples.Pane(Samples.Full), MotionLevel.Subtle, driver);
        driver.Tick(TimeSpan.Zero);

        window.Content = null;
        Dispatcher.UIThread.RunJobs();
        driver.Tick(MotionTokens.Default.SubtleDuration / 4);

        Assert.All(view.QueueRows, row =>
        {
            Assert.Equal(1, row.Opacity);
            Assert.Null(row.RenderTransform);
        });
        window.Close();
    }

    [AvaloniaFact]
    public void A_queue_that_first_appears_with_a_figure_change_still_settles_once()
    {
        QueueSettle.Reset();
        var driver = new ManualDriver();
        var pane = Samples.Pane("""{"sections":[{"title":"Awaiting you","items":[{"label":"Approvals pending","value":"0"}]}]}""");
        var (window, view) = Show(pane, MotionLevel.Subtle, driver);
        Assert.False(view.SettlePlayed);

        pane.Update("Awaiting you", "Approvals pending", "2");

        Assert.True(view.SettlePlayed);
        Assert.Equal(0, view.QueueRows[0].Opacity);
        window.Close();
    }

    [AvaloniaFact]
    public void Figures_that_moved_while_out_of_the_window_show_when_it_comes_back()
    {
        QueueSettle.Reset();
        var pane = Samples.Pane("{\"sections\":" + Samples.ServerSections + "}");
        var (window, view) = Show(pane, MotionLevel.Reduced);
        var scroll = (ScrollViewer)window.Content!;
        scroll.Content = null;
        Dispatcher.UIThread.RunJobs();

        pane.Update("Awaiting you", "Approvals pending", "5");
        scroll.Content = view;
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("5 approvals are waiting for your answer", view.QueueRows[0].TitleText.Text);
        window.Close();
    }

    [AvaloniaFact]
    public void The_selection_follows_its_item_when_the_queue_reorders()
    {
        QueueSettle.Reset();
        var pane = Samples.Pane("{\"sections\":" + Samples.ServerSections + "}");
        var (window, view) = Show(pane, MotionLevel.Reduced);
        view.Selection.Select(1);
        Assert.Equal(WaitingKind.Card, view.Selection.SelectedItem!.Kind);

        // No approvals any more: the card moves up to the first row and stays selected.
        pane.Update("Awaiting you", "Approvals pending", "0");

        Assert.Equal(0, view.Selection.Selected);
        Assert.Equal(WaitingKind.Card, view.Selection.SelectedItem!.Kind);
        window.Close();
    }

    [Fact]
    public void The_settle_curve_is_hidden_until_its_turn_then_eases_into_place()
    {
        var duration = TimeSpan.FromMilliseconds(160);

        Assert.Equal((0d, QueueSettle.Distance), QueueSettle.At(1, TimeSpan.FromMilliseconds(30), duration));
        var (opacity, dy) = QueueSettle.At(0, TimeSpan.FromMilliseconds(80), duration);
        Assert.InRange(opacity, 0.8, 0.95);
        Assert.InRange(dy, 0.1, 1);
        Assert.Equal((1d, 0d), QueueSettle.At(0, duration, duration));
        // Rows past the stagger cap start with the last staggered row, so a long queue still settles fast.
        Assert.Equal(QueueSettle.At(QueueSettle.MaxStaggeredRows, TimeSpan.FromMilliseconds(250), duration), QueueSettle.At(40, TimeSpan.FromMilliseconds(250), duration));
        Assert.Equal(TimeSpan.FromMilliseconds(160 + (4 * 40)), QueueSettle.Total(5, duration));
    }

    [AvaloniaFact]
    public void The_queue_is_a_keyboard_list_that_selects_scrolls_and_opens()
    {
        QueueSettle.Reset();
        WaitingItem? opened = null;
        var (window, view) = Show(Samples.Pane(Samples.Full, item => { opened = item; return true; }), MotionLevel.Reduced);
        var selection = view.Selection;
        var changes = 0;
        selection.Changed += (_, _) => changes++;

        Assert.Equal(5, selection.Count);
        Assert.Equal(-1, selection.Selected);
        selection.Activate();
        Assert.Null(opened);

        selection.Select(1);
        Assert.Equal(1, selection.Selected);
        Assert.True(view.QueueRows[1].IsSelected);
        Assert.True(view.QueueRows[1].ShowsSelectionBar);
        Assert.False(view.QueueRows[0].IsSelected);
        selection.Activate();
        Assert.Equal("Charles", opened!.Actor);
        Assert.Equal(1, changes);
        Assert.Throws<ArgumentOutOfRangeException>(() => selection.Select(5));

        selection.Clear();
        Assert.Equal(-1, selection.Selected);
        Assert.All(view.QueueRows, row => Assert.False(row.IsSelected));
        window.Close();
    }

    [AvaloniaFact]
    public void A_figure_that_moves_rebuilds_the_sentences_and_keeps_the_selection()
    {
        QueueSettle.Reset();
        var pane = Samples.Pane("{\"sections\":" + Samples.ServerSections + "}");
        var (window, view) = Show(pane, MotionLevel.Reduced);
        view.Selection.Select(1);

        pane.Update("Awaiting you", "Approvals pending", "3");

        Assert.Equal("3 approvals are waiting for your answer", view.QueueRows[0].TitleText.Text);
        Assert.Equal(7, view.Digest.QueueCount);
        Assert.Equal(1, view.Selection.Selected);
        Assert.True(view.QueueRows[1].IsSelected);

        window.Content = null;
        Dispatcher.UIThread.RunJobs();
        pane.Update("Awaiting you", "Approvals pending", "4");
        Assert.Equal(7, view.Digest.QueueCount);
        window.Close();
    }

    [AvaloniaFact]
    public void The_column_keeps_the_reading_measure_on_a_wide_pane()
    {
        QueueSettle.Reset();
        using var theme = new BundledTheme("void");
        var (window, view) = Show(Samples.Pane(Samples.Full), MotionLevel.Reduced);

        var column = view.Column;
        var cap = ThemeVisuals.ReadingMeasure(14) + DashboardView.RowChrome;
        Assert.Equal(cap, ((Grid)view.Content!).ColumnDefinitions[0].MaxWidth);
        // Every section takes the full column width, held at the left edge of the pane.
        Assert.Equal(cap, column.Bounds.Width, 1.0); // layout rounding
        Assert.Equal(0, column.Bounds.X);
        window.Close();
    }

    /// <summary>Frames on demand, so a test decides when time passes.</summary>
    internal sealed class ManualDriver : IFrameDriver
    {
        private readonly List<Action<TimeSpan>> _callbacks = [];

        public int Pending => _callbacks.Count;

        public void RequestFrame(Action<TimeSpan> callback) => _callbacks.Add(callback);

        public void Tick(TimeSpan at)
        {
            var due = _callbacks.ToArray();
            _callbacks.Clear();
            foreach (var callback in due) callback(at);
        }
    }
}

/// <summary>The settle is once per run (a static gate), so the tests that reset it do not run in parallel.</summary>
[CollectionDefinition(Name)]
public sealed class SettleGroup
{
    public const string Name = "Dashboard settle";
}
