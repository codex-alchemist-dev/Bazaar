using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Bazaar.Client.GitSolarSystem.Abstractions;
using Bazaar.Client.GitSolarSystem.Panes;

namespace Bazaar.Client.GitSolarSystem.Tests.Panes;

/// <summary>
/// The Git Solar System pane with the real bundled themes: the commit list mirror under the graph, as a desktop tab shows it. Frames
/// are saved when BAZAAR_SCREENSHOT_DIR is set; the rows carry no text joined with middle dots (doc 101 section 1.1).
/// </summary>
public sealed class GitSolarFramesTests
{
    [AvaloniaTheory]
    [InlineData("void")]
    [InlineData("paper")]
    public void The_solar_pane_renders_its_commit_rows_with_the_theme(string theme)
    {
        using var scope = new ThemeScope(theme);
        // Every head loads the Fluent theme under Bazaar's, so the list has a template; the scope puts the styles back afterwards.
        Avalonia.Application.Current!.Styles.Insert(0, new Avalonia.Themes.Fluent.FluentTheme());
        var source = new FakeGitSolarSource();
        using var pane = new GitSolarPaneViewModel(GitSolarFixtures.Descriptor(), source);
        var view = new GitSolarPaneView(pane);
        var window = Frames.Show(new Border { Padding = new Avalonia.Thickness(16), Child = view }, 900, 760);
        source.Push(new GitSolarUpdate.Snapshot(GitSolarFixtures.Snapshot()));
        var list = view.GetVisualDescendants().OfType<ListBox>().Single();
        Eventually.UntilUiIdle(() => list.ItemCount == 3, "rows rendered");
        window.UpdateLayout();

        Frames.Save(window, $"git-solar-{theme}");

        Assert.DoesNotContain(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text?.Contains(" · ", StringComparison.Ordinal) == true);
    }
}
