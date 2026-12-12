using Avalonia;
using Avalonia.Headless;
using Avalonia.Themes.Fluent;
using Bazaar.Client.Fonts;

[assembly: AvaloniaTestApplication(typeof(Bazaar.Client.Fonts.Avalonia.Tests.TestAppBuilder))]

namespace Bazaar.Client.Fonts.Avalonia.Tests;

public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<Application>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .WithBazaarFonts()
            .AfterSetup(_ => Application.Current!.Styles.Add(new FluentTheme()));
}
