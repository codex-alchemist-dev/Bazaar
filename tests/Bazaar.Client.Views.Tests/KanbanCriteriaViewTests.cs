using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Client.RyuseiFuda.Board;
using Bazaar.Client.RyuseiFuda.Panes;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Views.Tests;

/// <summary>The acceptance criteria pane (doc 12): the board's criteria, who passed them, and no control that sets a pass.</summary>
public class KanbanCriteriaViewTests
{
    private static readonly Guid _project = Guid.CreateVersion7();
    private static readonly Guid _a = Guid.CreateVersion7();
    private static readonly Guid _b = Guid.CreateVersion7();

    private sealed class FakeClient : IKanbanCriteriaClient
    {
        public int Calls { get; private set; }

        public Task<CriteriaListResult> ListAsync(Guid projectId, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult<CriteriaListResult>(new CriteriaListResult.Listed(
            [
                new CardCriteria(_a,
                [
                    new CriterionState(Guid.CreateVersion7(), "The build passes on the pull request", ["Open the pull request", "Read the server check"], "gate", true, "system",
                        Guid.Parse("a1b2c3d4-0000-7000-8000-000000000001"), DateTimeOffset.Parse("2026-12-09T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture)),
                    new CriterionState(Guid.CreateVersion7(), "A reviewer finds the wording clear", [], "reviewer", false, null, null, null),
                ]),
                new CardCriteria(_b,
                [
                    new CriterionState(Guid.CreateVersion7(), "Docs match the build", [], "reviewer", true, "owner:abc", null, DateTimeOffset.Parse("2026-12-09T11:30:00Z", System.Globalization.CultureInfo.InvariantCulture)),
                ]),
            ]));
        }
    }

    private static (Control View, FakeClient Client) Build(bool connected = true)
    {
        var client = new FakeClient();
        var context = connected ? new PaneModuleContext().With<IKanbanCriteriaClient>(client) : new PaneModuleContext();
        var registry = PaneRegistry.Compose([new KanbanCriteriaPaneModule()], context);
        var model = JsonSerializer.SerializeToElement(new
        {
            projectId = _project,
            cards = new[] { new { id = _a, title = "Add the verifier hook" }, new { id = _b, title = "Update doc 12" } },
        });
        var pane = registry.Create(new PaneDescriptor(PaneKinds.RyuseiCriteria, "Acceptance criteria", string.Empty, model));
        return (registry.CreateView(pane), client);
    }

    private static T Named<T>(Control root, string name)
        where T : Control =>
        root.GetVisualDescendants().OfType<T>().Single(c => AutomationProperties.GetName(c) == name);

    private static async Task<Window> ShowAsync(Control view)
    {
        var window = new Window { Content = view, Width = 760, Height = 520 };
        window.Show();
        await Task.Delay(300);
        return window;
    }

    [AvaloniaFact]
    public async Task Opening_the_pane_reads_the_board_and_shows_each_card_with_its_counts_and_who_passed()
    {
        (Control view, FakeClient client) = Build();
        var window = await ShowAsync(view);

        Assert.Equal(1, client.Calls);
        Assert.Equal("2 of 3 criteria met on 2 cards", Named<TextBlock>(view, "Criteria summary").Text);
        Assert.Equal("Add the verifier hook · 1 of 2 met", Named<TextBlock>(view, "Card Add the verifier hook").Text);
        Assert.Contains("Met", Named<TextBlock>(view, "Criterion The build passes on the pull request").Text);
        Assert.Contains("Not met", Named<TextBlock>(view, "Criterion A reviewer finds the wording clear").Text);
        var texts = view.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? string.Empty).ToList();
        Assert.Contains(texts, t => t.StartsWith("Passed by the server check a1b2c3d4", StringComparison.Ordinal));
        Assert.Contains(texts, t => t.StartsWith("Passed by a reviewer", StringComparison.Ordinal));
        Assert.Contains(texts, t => t == "Waiting for a named reviewer");

        SaveScreenshot(window, "criteria-pane.png");
    }

    [AvaloniaFact]
    public async Task The_only_button_is_refresh_so_nothing_on_the_pane_sets_a_pass()
    {
        (Control view, FakeClient client) = Build();
        await ShowAsync(view);

        var button = Assert.Single(view.GetVisualDescendants().OfType<Button>());
        Assert.Equal("Refresh criteria", AutomationProperties.GetName(button));
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Task.Delay(100);
        Assert.Equal(2, client.Calls);
    }

    [AvaloniaFact]
    public async Task Without_a_client_the_pane_says_it_is_not_connected_and_refresh_is_disabled()
    {
        (Control view, _) = Build(connected: false);
        var window = await ShowAsync(view);

        Assert.Equal("Criteria are not connected to a server.", Named<TextBlock>(view, "Criteria message").Text);
        Assert.False(Named<Button>(view, "Refresh criteria").IsEnabled);

        SaveScreenshot(window, "criteria-pane-not-connected.png");
    }

    private static void SaveScreenshot(Window window, string name)
    {
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        var dir = Environment.GetEnvironmentVariable("BAZAAR_SCREENSHOT_DIR");
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
            using var file = File.Create(Path.Combine(dir, name));
            frame.Save(file, new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        }
    }
}
