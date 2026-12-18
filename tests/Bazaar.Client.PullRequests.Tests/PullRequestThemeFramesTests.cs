using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.VisualTree;
using Bazaar.Contracts.GitHub;

namespace Bazaar.Client.PullRequests.Tests;

/// <summary>
/// The PR summary and its native diff with the real bundled themes (doc 101 section 6): the added and removed bars take the health
/// pair colours and follow a live theme switch. Frames are saved when BAZAAR_SCREENSHOT_DIR is set.
/// </summary>
public sealed class PullRequestThemeFramesTests
{
    [AvaloniaTheory]
    [InlineData("void")]
    [InlineData("paper")]
    public async Task The_summary_and_diff_take_their_colours_from_the_theme(string theme)
    {
        using var scope = new ThemeScope(theme);
        var client = new FakePullRequestClient();
        client.Summaries.Enqueue(Rig.Summary());
        var settings = Rig.Settings(foldedFullDiff: true);
        var vm = new PullRequestSummaryViewModel(Rig.Row(), client, new OwnerMergeGate(new FakeBiometric(), new FakeSigner(), Rig.Human, settings), settings);
        await vm.LoadAsync(TestContext.Current.CancellationToken);
        client.Hunks.Enqueue(new PrHunksReply(
            PrHunksStatus.Ok, Rig.HeadA, "src/widget.cs",
            [new PrHunk("@@ -10,4 +10,5 @@ public sealed class Widget", 10, 4, 10, 5,
                [" public int Size { get; }", "-public string Label => Name;", "+public string Label => Name.Trim();", "+public bool IsEmpty => Size == 0;", " public override string ToString() => Label;"])],
            null));
        await vm.OpenDiffAsync("src/widget.cs", TestContext.Current.CancellationToken);

        var window = Frames.Show(new PullRequestSummaryView { DataContext = vm });
        Frames.Save(window, $"pr-summary-{theme}");

        var added = window.GetVisualDescendants().OfType<Border>().First(b => b.Name == "DiffLine_Added");
        var before = ThemeScope.Colour("color.health.healthy.background");
        Assert.Equal(before, ((ISolidColorBrush)added.BorderBrush!).Color);

        ThemeScope.Apply(theme == "void" ? "paper" : "void");
        Assert.NotEqual(before, ((ISolidColorBrush)added.BorderBrush!).Color);
        Assert.Equal(ThemeScope.Colour("color.health.healthy.background"), ((ISolidColorBrush)added.BorderBrush!).Color);
    }
}
