using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Observatory.Avalonia.Tests;

public sealed class ObservatoryPaneViewHeadlessTests
{
    private sealed class Feed(ObservatorySnapshot snapshot) : IObservatoryFeed
    {
        public int Reads { get; private set; }

        public ValueTask<ObservatorySnapshot> ReadAsync(CancellationToken cancellationToken)
        {
            Reads++;
            return ValueTask.FromResult(snapshot);
        }
    }

    private static readonly ObservatorySnapshot _card = new(
        ObservatoryFeedStatus.Available,
        [
            new ObservatorySectionView("Usage today", [new ObservatoryRow("Calls", "3"), new ObservatoryRow("Estimated cost", "unknown")]),
            new ObservatorySectionView("Lanes", []),
        ]);

    private static void Pump(Window window)
    {
        for (var i = 0; i < 2; i++)
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    }

    private static Window Show(Control view)
    {
        var window = new Window { Width = 900, Height = 700, Content = view };
        window.Show();
        Pump(window);
        return window;
    }

    private static string[] Texts(Window window) => window.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? string.Empty).ToArray();

    [AvaloniaFact]
    public async Task The_pane_mounts_reads_the_card_and_shows_every_section_and_figure()
    {
        var feed = new Feed(_card);
        var pane = new ObservatoryPaneViewModel(feed);

        var window = Show(ObservatoryPaneView.Create(pane));
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Pump(window);

        Assert.Equal(1, feed.Reads);
        var texts = Texts(window);
        Assert.Contains("Usage today", texts);
        Assert.Contains("Lanes", texts);
        Assert.Contains("Calls", texts);
        Assert.Contains("unknown", texts);
        Assert.Contains("Nothing to show.", texts);
        Assert.Contains(ObservatoryPaneViewModel.CostNote, texts);
    }

    [AvaloniaFact]
    public async Task A_server_without_the_module_shows_the_words_and_no_note()
    {
        var pane = new ObservatoryPaneViewModel(new Feed(ObservatorySnapshot.Of(ObservatoryFeedStatus.ModuleAbsent)));
        await pane.RefreshAsync(TestContext.Current.CancellationToken);

        var window = Show(ObservatoryPaneView.Create(pane));

        var texts = Texts(window);
        Assert.Contains("This server has no Observatory module.", texts);
        Assert.DoesNotContain(ObservatoryPaneViewModel.CostNote, texts);
    }

    [AvaloniaFact]
    public void The_module_registers_the_pane_kind_and_builds_a_view_for_it()
    {
        var module = new ObservatoryPaneModule();
        Assert.Equal(PaneKinds.Observatory, module.Id);
        Assert.Equal(["nav.observatory"], ObservatoryPaneModule.Commands.Select(c => c.Id));
        Assert.Contains(PaneKinds.Observatory, module.Manifest.PaneKinds);
    }

    [AvaloniaFact]
    public async Task Sections_are_raised_cards_that_follow_a_theme_change()
    {
        const string key = "Bazaar.brush.color.surface.raised";
        var first = new global::Avalonia.Media.SolidColorBrush(global::Avalonia.Media.Color.Parse("#102030"));
        global::Avalonia.Application.Current!.Resources[key] = first;
        try
        {
            var pane = new ObservatoryPaneViewModel(new Feed(_card));
            var window = Show(ObservatoryPaneView.Create(pane));
            await Task.Delay(50, TestContext.Current.CancellationToken);
            Pump(window);
            var card = Assert.IsType<Border>(window.GetVisualDescendants().OfType<StackPanel>().First(p => p.Name?.StartsWith("Section_", StringComparison.Ordinal) == true).Parent);
            Assert.Same(first, card.Background);

            var next = new global::Avalonia.Media.SolidColorBrush(global::Avalonia.Media.Color.Parse("#304050"));
            global::Avalonia.Application.Current.Resources[key] = next;
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Same(next, card.Background);
        }
        finally
        {
            global::Avalonia.Application.Current!.Resources.Remove(key);
        }
    }
}
