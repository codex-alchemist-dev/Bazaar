using Avalonia.Headless.XUnit;
using Bazaar.Client.FirstRun.Tests;
using Bazaar.Client.Walkthrough.Avalonia;

namespace Bazaar.Client.Walkthrough.Tests;

/// <summary>
/// Frames of the walkthrough's first page with the real bundled themes (doc 101 section 7, unit B7), at 1500×950 in Void, Graphite
/// and Paper. PNGs are written only when <c>BAZAAR_SCREENSHOT_DIR</c> is set; the non-blank check always runs.
/// </summary>
public class WalkthroughFramesTests
{
    [AvaloniaTheory]
    [InlineData("void")]
    [InlineData("graphite")]
    [InlineData("paper")]
    public async Task The_first_page(string themeName)
    {
        using var theme = new BundledTheme(themeName);
        var model = new WalkthroughViewModel(new FakeStore(), new FakeFacts(WalkthroughFacts.None), new FakeActions());
        var window = FirstRunFrames.Page(1500, 950, WalkthroughView.Create(model));
        await model.StartAsync(TestContext.Current.CancellationToken);

        FirstRunFrames.Save(window, $"walkthrough-first-{themeName}-1500");
        window.Close();
    }
}
