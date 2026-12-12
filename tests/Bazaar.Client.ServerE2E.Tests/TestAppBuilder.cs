using Avalonia;
using Avalonia.Headless;

[assembly: AvaloniaTestApplication(typeof(Bazaar.Client.ServerE2E.Tests.TestAppBuilder))]

namespace Bazaar.Client.ServerE2E.Tests;

/// <summary>The shipped application class, so controls render with the theme the real client has (a bare Application draws no text boxes or buttons).</summary>
public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<Bazaar.Client.Core.App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}
