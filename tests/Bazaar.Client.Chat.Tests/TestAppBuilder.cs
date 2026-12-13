using Avalonia;
using Avalonia.Headless;
using Avalonia.Themes.Fluent;
using Bazaar.Client.Fonts;

[assembly: AvaloniaTestApplication(typeof(Bazaar.Client.Chat.Tests.TestAppBuilder))]

namespace Bazaar.Client.Chat.Tests;

public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<Application>()
            .UseSkia()
            // The bundled Inter, Space Grotesk and JetBrains Mono, as every head registers them, so frames show the real type.
            .WithBazaarFonts()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            // Without a theme an ItemsControl has no template, so its items are never realized.
            .AfterSetup(_ => Application.Current!.Styles.Add(new FluentTheme()));
}
