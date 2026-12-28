using Avalonia.Controls;
using Avalonia.Headless.XUnit;

namespace Bazaar.Client.Linux.Tests;

public class FirstRunScreensTests
{
    [Theory]
    [InlineData(new string[0], false, false)]
    [InlineData(new[] { "--sign-in" }, true, false)]
    [InlineData(new[] { "--create-company" }, false, true)]
    [InlineData(new[] { "--sign-in", "--create-company" }, true, true)]
    [InlineData(new[] { "--first-run" }, true, true)]
    [InlineData(new[] { "--other" }, false, false)]
    public void Parse_reads_the_switches(string[] args, bool signIn, bool company)
    {
        Assert.Equal((signIn, company), FirstRunScreens.Parse(args));
    }

    [Fact]
    public void TryBuild_returns_null_without_switches()
    {
        Assert.Null(FirstRunScreens.TryBuild([]));
    }

    [AvaloniaFact]
    public void TryBuild_builds_both_screens_for_first_run()
    {
        var screen = FirstRunScreens.TryBuild([FirstRunScreens.FirstRunSwitch]);

        Assert.NotNull(screen);
        Assert.False(screen.IsCompleted);
        var panel = Assert.IsType<StackPanel>(Assert.IsType<ScrollViewer>(screen.View).Content);
        // The walkthrough card, the composer and profile hosts, the sign-in screen and the create-company screen.
        Assert.Equal(5, panel.Children.Count);
    }

    [AvaloniaFact]
    public void TryBuild_builds_one_screen_for_one_switch()
    {
        var screen = FirstRunScreens.TryBuild([FirstRunScreens.SignInSwitch]);

        Assert.NotNull(screen);
        var panel = Assert.IsType<StackPanel>(Assert.IsType<ScrollViewer>(screen.View).Content);
        Assert.Single(panel.Children);
    }
}
