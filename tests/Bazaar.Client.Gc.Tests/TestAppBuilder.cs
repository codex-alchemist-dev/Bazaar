using Avalonia;
using Avalonia.Headless;
using Avalonia.Themes.Fluent;
using Bazaar.Client.Fonts;

[assembly: AvaloniaTestApplication(typeof(Bazaar.Client.Gc.Tests.TestAppBuilder))]

namespace Bazaar.Client.Gc.Tests;

/// <summary>Builds the Avalonia application for headless tests: no display server is needed.</summary>
public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<Application>()
            .UseSkia()
            // The bundled Inter, Space Grotesk and JetBrains Mono, as every head registers them, so frames show the real type.
            .WithBazaarFonts()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            // Without a theme a ScrollViewer has no template, so the rail's rows are never laid out.
            .AfterSetup(_ => Application.Current!.Styles.Add(new FluentTheme()));
}
