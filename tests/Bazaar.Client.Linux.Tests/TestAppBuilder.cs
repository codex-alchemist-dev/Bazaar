using Avalonia;
using Avalonia.Headless;
using Bazaar.Client.Core;
using Bazaar.Client.Fonts;

[assembly: AvaloniaTestApplication(typeof(Bazaar.Client.Linux.Tests.TestAppBuilder))]

namespace Bazaar.Client.Linux.Tests;

/// <summary>Builds the Avalonia application for headless tests: no display server is needed.</summary>
public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            // The bundled fonts, as the head registers them, so rendered frames show Inter and JetBrains Mono rather than a fallback.
            .WithBazaarFonts();
}
