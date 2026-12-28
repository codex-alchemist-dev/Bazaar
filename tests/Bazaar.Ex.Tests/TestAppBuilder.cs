using Avalonia;
using Avalonia.Headless;
using Bazaar.Client.Fonts;
using Bazaar.Ex.Tests;

[assembly: AvaloniaTestApplication(typeof(TestAppBuilder))]

namespace Bazaar.Ex.Tests;

public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<Application>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            // The bundled Inter, Space Grotesk and JetBrains Mono, as every head registers them, so the key layer frames show the real type.
            .WithBazaarFonts();
}
