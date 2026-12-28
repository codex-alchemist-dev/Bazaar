using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Bazaar.Client.FirstRun.Tests;
using Bazaar.Client.SignIn.Avalonia;

namespace Bazaar.Client.SignIn.Tests;

/// <summary>
/// Frames of the sign-in screen with the real bundled themes (doc 101 section 7, unit B7): step 1 and step 2 at 1500×950 in Void,
/// Graphite and Paper, and step 1 at the compact 900 width in Void. PNGs are written only when <c>BAZAAR_SCREENSHOT_DIR</c> is set;
/// the non-blank check always runs.
/// </summary>
public class SignInFramesTests
{
    [AvaloniaTheory]
    [InlineData("void", 1500)]
    [InlineData("graphite", 1500)]
    [InlineData("paper", 1500)]
    [InlineData("void", 900)]
    public async Task Step_one_open_the_page(string themeName, int width)
    {
        using var theme = new BundledTheme(themeName);
        var model = new SignInViewModel(new FakeService(), new FakeLauncher());
        var window = FirstRunFrames.Page(width, 950, SignInView.Create(model));
        await model.StartAsync();

        FirstRunFrames.Save(window, $"signin-step1-{themeName}-{width}");
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData("void")]
    [InlineData("graphite")]
    [InlineData("paper")]
    public async Task Step_two_paste_the_code(string themeName)
    {
        using var theme = new BundledTheme(themeName);
        var model = new SignInViewModel(new FakeService(), new FakeLauncher());
        var window = FirstRunFrames.Page(1500, 950, SignInView.Create(model));
        await model.StartAsync();
        FirstRunFrames.Find<Button>(window, SignInView.Ids.OpenPage).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        model.OpenSignInPageCommand.Execute(null);
        await Task.Delay(20, TestContext.Current.CancellationToken);
        FirstRunFrames.Find<TextBox>(window, SignInView.Ids.Code).Text = "7Q4M-2KXP";

        FirstRunFrames.Save(window, $"signin-step2-{themeName}-1500");
        window.Close();
    }
}
