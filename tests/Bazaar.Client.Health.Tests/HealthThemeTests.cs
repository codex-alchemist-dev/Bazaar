using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Health.Tests;

/// <summary>The health panes take every colour from the theme (doc 101 sections 1.1 and 6) and render in the bundled themes.</summary>
public class HealthThemeTests
{
    private const string _health = """
        {"projects":[
          {"projectId":"codex","asOf":"2026-11-17","status":"alert","reasons":[{"kind":"build-failure-streak","message":"3 red builds in a row"},{"kind":"flaky-tests","message":"4 tests failed and then passed on retry"}]},
          {"projectId":"ryusei","asOf":"2026-11-17","status":"noData","reasons":[]},
          {"projectId":"kodo","asOf":"2026-11-16","status":"healthy","reasons":[]}
        ]}
        """;

    private static Control View(string kind, string model)
    {
        var registry = PaneTestSupport.CreateRegistry();
        return registry.CreateView(registry.Create(PaneTestSupport.Descriptor(kind, model)));
    }

    private static IBrush Token(string token) => (IBrush)Application.Current!.FindResource("Bazaar.brush." + token)!;

    [AvaloniaFact]
    public void A_status_is_a_pill_and_no_data_never_takes_the_healthy_colour()
    {
        ThemedFrames.Apply("void");
        var view = View(PaneKinds.Health, _health);
        var window = new Window { Content = view, Width = 900, Height = 700 };
        window.Show();

        Border Pill(string word) => view.GetLogicalDescendants().OfType<Border>().Single(b => b.Child is TextBlock { Text: var text } && text == word);
        Assert.Same(Token("color.health.failing.background"), Pill("Alert").Background);
        Assert.Same(Token("color.health.unobserved.background"), Pill("No data").Background);
        Assert.Same(Token("color.health.healthy.background"), Pill("Healthy").Background);

        var card = view.GetLogicalDescendants().OfType<Border>().Single(b => AutomationProperties.GetName(b) == "codex: Alert as of 2026-11-17");
        Assert.Same(Token("color.surface.raised"), card.Background);
        ThemedFrames.Apply("paper");
        Assert.Same(Token("color.surface.raised"), card.Background);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData("void")]
    [InlineData("paper")]
    public void Health_panes_render_in_the_bundled_themes(string theme)
    {
        ThemedFrames.Apply(theme);
        ThemedFrames.Save(ThemedFrames.Pane("Project health", View(PaneKinds.Health, _health)), $"health-{theme}", 900, 700);
    }
}
