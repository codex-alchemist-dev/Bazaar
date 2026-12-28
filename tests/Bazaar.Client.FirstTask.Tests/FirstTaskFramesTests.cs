using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Bazaar.Client.FirstRun.Tests;
using Bazaar.Client.FirstTask.Avalonia;

namespace Bazaar.Client.FirstTask.Tests;

/// <summary>
/// Frames of the first-task composer with the real bundled themes (doc 101 section 7, unit B7), at 1500×950 in Void, Graphite and
/// Paper. PNGs are written only when <c>BAZAAR_SCREENSHOT_DIR</c> is set; the non-blank check always runs.
/// </summary>
public class FirstTaskFramesTests
{
    [AvaloniaTheory]
    [InlineData("void")]
    [InlineData("graphite")]
    [InlineData("paper")]
    public async Task The_composer(string themeName)
    {
        using var theme = new BundledTheme(themeName);
        var model = new FirstTaskViewModel(new FirstTaskViewHeadlessTests.Sender(), new FirstTaskViewHeadlessTests.Targets());
        var window = FirstRunFrames.Page(1500, 950, FirstTaskView.Create(model));
        await model.StartAsync(TestContext.Current.CancellationToken);
        FirstRunFrames.Find<TextBox>(window, FirstTaskView.Ids.Text).Text = "Summarise the repository and list three things to tidy up first.";

        FirstRunFrames.Save(window, $"firsttask-{themeName}-1500");
        window.Close();
    }
}
