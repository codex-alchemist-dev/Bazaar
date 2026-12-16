using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.VisualTree;
using Bazaar.Client.GitGui.Diff;
using Bazaar.Client.GitGui.Panes;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Contracts.Git;

namespace Bazaar.Client.GitGui.Tests;

/// <summary>
/// The Git views with the real bundled themes (doc 101 section 6, literal sweep): every colour comes from a token, so the frames look
/// right in Void and Paper and a live theme switch recolours an existing view. Frames are saved when BAZAAR_SCREENSHOT_DIR is set.
/// </summary>
public sealed class GitThemeFramesTests
{
    private const string _patch =
        "@@ -12,7 +12,8 @@ public sealed class Ledger\n" +
        "     private readonly List<Entry> _entries = [];\n" +
        " \n" +
        "-    public decimal Total => _entries.Sum(e => e.Amount);\n" +
        "+    public decimal Total => _entries.Where(e => !e.Voided).Sum(e => e.Amount);\n" +
        "+\n" +
        "+    public int Count => _entries.Count;\n" +
        " \n" +
        "-    public void Add(Entry entry) => _entries.Add(entry);\n" +
        "+    public void Add(Entry entry) => _entries.Add(entry ?? throw new ArgumentNullException(nameof(entry)));\n" +
        " }\n";

    private static readonly GitPrFileDto _ledger = new("src/Ledger.cs", "modified", 4, 2, _patch, false);

    [AvaloniaTheory]
    [InlineData("void")]
    [InlineData("paper")]
    public void The_diff_takes_its_colours_from_the_theme_and_follows_a_live_switch(string theme)
    {
        using var scope = new ThemeScope(theme);
        var window = Frames.Show(Pane(NativeDiffSurface.CreateControl(DiffParser.Parse(_ledger))));
        Frames.Save(window, $"git-diff-{theme}");

        var added = window.GetVisualDescendants().OfType<Border>().First(b => b.Name == "DiffMarker" && b.Child is TextBlock { Text: "+" });
        var removed = window.GetVisualDescendants().OfType<Border>().First(b => b.Name == "DiffMarker" && b.Child is TextBlock { Text: "-" });
        var before = ThemeScope.Colour("color.health.healthy.background");
        Assert.Equal(before, Colour(added.Background));
        Assert.Equal(ThemeScope.Colour("color.health.failing.background"), Colour(removed.Background));

        ThemeScope.Apply(theme == "void" ? "paper" : "void");
        var after = ThemeScope.Colour("color.health.healthy.background");
        Assert.NotEqual(before, after);
        Assert.Equal(after, Colour(added.Background));
    }

    [AvaloniaTheory]
    [InlineData("void")]
    [InlineData("paper")]
    public async Task The_pull_request_pane_renders_with_the_theme(string theme)
    {
        using var scope = new ThemeScope(theme);
        var client = new InMemoryGitGuiClient();
        var summary = new GitPrSummaryDto(
            "github", "acme/widgets", 42, "Skip voided entries in the ledger total", "ada", "open", false, Fixtures.Head1, "fix/ledger-void", "main", 1);
        client.Set(
            new GitPrDetailDto(summary, "Voided entries were still counted in the total. This filters them out and adds a count.", 1, 4, 2, [new GitReviewDto("ben", "approve", Fixtures.Head1, 1)]),
            [_ledger],
            [Fixtures.Check("success", "build"), Fixtures.Check("success", "test")]);
        // No provider UI, so the frame shows the neutral state words the pane falls back to.
        var registry = Fixtures.Registry(client);
        var pane = (GitPrPaneViewModel)registry.Create(Fixtures.Descriptor("git.pr", """{"provider":"github","repo":"acme/widgets","number":42}"""));
        await pane.Detail.LoadAsync(TestContext.Current.CancellationToken);
        pane.Detail.SelectFile("src/Ledger.cs");

        var window = Frames.Show(Pane(registry.CreateView(pane)));
        Frames.Save(window, $"git-pr-{theme}");

        var author = window.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == "ada");
        Assert.Equal(ThemeScope.Colour("color.text.secondary"), Colour(author.Foreground));
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text?.Contains(" · ", StringComparison.Ordinal) == true);
        // Check states are words in state pills, never the wire value after a colon.
        Assert.Equal(2, window.GetVisualDescendants().OfType<TextBlock>().Count(t => t.Text == "Passed"));
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text?.EndsWith(": success", StringComparison.Ordinal) == true);
    }

    private static Border Pane(Control body) => new() { Padding = new Thickness(16), Child = body };

    private static Color Colour(IBrush? brush) => Assert.IsAssignableFrom<ISolidColorBrush>(brush).Color;
}
