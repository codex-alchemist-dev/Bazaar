using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;

namespace Bazaar.Client.Mobile.Tests;

/// <summary>
/// The radial menu takes its colours from theme tokens (doc 101 sections 1.1 and 6): overlay discs with a hairline, and the accent
/// with on-accent text for the disc under the finger. It follows a live theme switch and renders at phone size in the bundled themes.
/// </summary>
public class RadialMenuViewThemeTests
{
    private static IBrush Token(string key) => (IBrush)Application.Current!.FindResource(key)!;

    private static Border Disc(RadialMenuView view, string label) =>
        view.Children.OfType<Border>().Single(b => b.Child is TextBlock { Text: var text } && text == label);

    private static RadialMenuView Menu()
    {
        var sectors = AndroidSettings.DefaultRadialSectors;
        return new RadialMenuView(sectors, new RadialGeometry(sectors));
    }

    [AvaloniaFact]
    public void Discs_are_overlay_surfaces_and_the_highlighted_one_takes_the_accent()
    {
        ThemedFrames.Apply("void");
        var view = Menu();
        var window = new Window { Content = new Canvas { Children = { view } }, Width = 412, Height = 915 };
        window.Show();

        view.Highlight(RadialSlot.ForSector("Approvals"), dictating: false);

        var lit = Disc(view, "Approvals");
        Assert.Same(Token(RadialMenuView.HighlightToken), lit.Background);
        Assert.Same(Token(RadialMenuView.HighlightTextToken), ((TextBlock)lit.Child!).Foreground);
        var rest = Disc(view, "Reply");
        Assert.Same(Token(RadialMenuView.SurfaceToken), rest.Background);
        Assert.Same(Token(RadialMenuView.BorderToken), rest.BorderBrush);
        Assert.Same(Token(RadialMenuView.TextToken), ((TextBlock)rest.Child!).Foreground);

        view.Highlight(RadialSlot.Centre, dictating: true);
        Assert.Same(Token(RadialMenuView.HighlightToken), Disc(view, RadialMenuView.CentreLabel).Background);
        Assert.Same(Token(RadialMenuView.SurfaceToken), Disc(view, "Approvals").Background);

        ThemedFrames.Apply("paper");
        Assert.Same(Token(RadialMenuView.SurfaceToken), Disc(view, "Reply").Background);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData("void")]
    [InlineData("paper")]
    public void Radial_menu_renders_at_phone_size_in_the_bundled_themes(string theme)
    {
        ThemedFrames.Apply(theme);
        var view = Menu();
        Canvas.SetLeft(view, 206);
        Canvas.SetTop(view, 560);
        var screen = new Canvas { Children = { view } };
        screen.Bind(Panel.BackgroundProperty, screen.GetResourceObservable("Bazaar.brush.color.background.base"));
        ThemedFrames.Save(screen, $"radial-{theme}", 412, 915, () => view.Highlight(RadialSlot.ForSector("Approvals"), dictating: false));
    }
}
