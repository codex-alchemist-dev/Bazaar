using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;

namespace Bazaar.Client.Mobile.Tests;

/// <summary>
/// The radial menu takes its colours from theme tokens (doc 101 sections 1.1 and 6, doc 93 Materials): translucent material discs (the
/// material tint at the material opacity) with a strong hairline, and the accent with on-accent text for the disc under the finger. It
/// follows a live theme switch and renders at phone size in the bundled themes.
/// </summary>
public class RadialMenuViewThemeTests
{
    private static IBrush Token(string key) => (IBrush)Application.Current!.FindResource(key)!;

    // The resting disc is the material tint at the material opacity, not the token brush itself.
    private static void AssertMaterial(IBrush? background)
    {
        var brush = Assert.IsType<ISolidColorBrush>(background, exactMatch: false);
        Assert.Equal(((ISolidColorBrush)Token(RadialMenuView.SurfaceToken)).Color, brush.Color);
        Assert.Equal((double)Application.Current!.FindResource("Bazaar.material.opacity")!, brush.Opacity);
    }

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
        AssertMaterial(rest.Background);
        Assert.Same(Token(RadialMenuView.BorderToken), rest.BorderBrush);
        Assert.Same(Token(RadialMenuView.TextToken), ((TextBlock)rest.Child!).Foreground);

        view.Highlight(RadialSlot.Centre, dictating: true);
        Assert.Same(Token(RadialMenuView.HighlightToken), Disc(view, RadialMenuView.CentreLabel).Background);
        AssertMaterial(Disc(view, "Approvals").Background);

        // A live switch retints the resting discs and the lit one keeps the accent (a later binding replaced the material one).
        ThemedFrames.Apply("paper");
        AssertMaterial(Disc(view, "Reply").Background);
        Assert.Same(Token(RadialMenuView.HighlightToken), Disc(view, RadialMenuView.CentreLabel).Background);
        Assert.Same(Token(RadialMenuView.BorderToken), Disc(view, "Reply").BorderBrush);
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
