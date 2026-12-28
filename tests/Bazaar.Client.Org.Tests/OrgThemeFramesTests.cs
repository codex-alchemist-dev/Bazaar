using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.VisualTree;
using Bazaar.Client.Org.Panes;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Org.Tests;

/// <summary>
/// The Org pane with the real bundled themes (doc 101 section 6, literal sweep): quieter rows take the muted text token instead of
/// a lowered opacity, and a live theme switch recolours the open view. Frames are saved when BAZAAR_SCREENSHOT_DIR is set.
/// </summary>
public sealed class OrgThemeFramesTests
{
    private const string _model = """
        {"projects":[{"id":"p1","name":"Bazaar"}],
         "agents":[{"id":"a","name":"Ada"},{"id":"b","name":"Ben"},{"id":"c","name":"Cy"},{"id":"d","name":"Dee"},{"id":"e","name":"Eli"}],
         "edges":[
          {"id":"e1","kind":"reports_to","fromAgentId":"b","toAgentId":"a","projectId":null,"startsAt":"2026-01-01T00:00:00Z","endsAt":null},
          {"id":"e2","kind":"reports_to","fromAgentId":"c","toAgentId":"b","projectId":null,"startsAt":"2026-01-01T00:00:00Z","endsAt":null},
          {"id":"e3","kind":"reports_to","fromAgentId":"d","toAgentId":"b","projectId":null,"startsAt":"2026-01-01T00:00:00Z","endsAt":null},
          {"id":"e4","kind":"reports_to","fromAgentId":"e","toAgentId":"a","projectId":null,"startsAt":"2026-01-01T00:00:00Z","endsAt":null},
          {"id":"e5","kind":"lent_to","fromAgentId":"b","toAgentId":"a","projectId":"p1","startsAt":"2026-02-01T00:00:00Z","endsAt":"2026-03-01T00:00:00Z"},
          {"id":"e6","kind":"lent_to","fromAgentId":"c","toAgentId":"a","projectId":"p1","startsAt":"2026-02-01T00:00:00Z","endsAt":"2099-03-01T00:00:00Z"}
         ]}
        """;

    [AvaloniaTheory]
    [InlineData("void")]
    [InlineData("paper")]
    public void The_org_pane_takes_its_colours_from_the_theme_and_follows_a_live_switch(string theme)
    {
        using var scope = new ThemeScope(theme);
        var registry = PaneRegistry.Compose(OrgPanes.Modules);
        var pane = Assert.IsType<OrgPaneViewModel>(registry.Create(new PaneDescriptor("bazaar.org", "Org", "org", JsonElement.Parse(_model))));
        var window = Frames.Show(new Border { Padding = new Thickness(16), Child = registry.CreateView(pane) });
        Frames.Save(window, $"org-company-{theme}");

        var combo = window.GetVisualDescendants().OfType<ComboBox>().Single();
        combo.SelectedIndex = 1;
        Frames.Save(window, $"org-project-{theme}");

        var ended = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text?.EndsWith("ended", StringComparison.Ordinal) == true);
        var before = ThemeScope.Colour("color.text.muted");
        Assert.Equal(before, Colour(ended.Foreground));
        Assert.Equal(1, ended.Opacity);

        ThemeScope.Apply(theme == "void" ? "paper" : "void");
        Assert.NotEqual(before, Colour(ended.Foreground));
        Assert.Equal(ThemeScope.Colour("color.text.muted"), Colour(ended.Foreground));
    }

    private static Color Colour(IBrush? brush) => Assert.IsAssignableFrom<ISolidColorBrush>(brush).Color;
}
