using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Bazaar.Client.Motion.Avalonia;

namespace Bazaar.Client.Mobile.Tests;

/// <summary>
/// Every radial sector is a separate, unobstructed target of at least 48 dp (doc 29, Radial and dictation; doc 93 targets; doc 101
/// section 6.1): no disc overlaps another or the centre disc, and the whole menu stays inside the phone window, at 412 and 360 dp wide.
/// </summary>
public class RadialMenuViewLayoutTests
{
    /// <summary>
    /// Checks the rendered discs of <paramref name="view"/> in <paramref name="window"/>: each is at least 48 dp, inside the window, and
    /// clear of every other disc by <see cref="RadialGeometry.MinGapDp"/>. The discs are circles, so clearance is measured between the
    /// circles their bounds describe. Layout rounding snaps each disc to whole pixels, which can take up to a pixel off a gap; the exact
    /// gap is checked on the geometry in <see cref="RadialGeometryTests"/>.
    /// </summary>
    public static void AssertSeparateDiscsInside(RadialMenuView view, Window window, string where)
    {
        const double layoutRounding = 1;
        var discs = view.Children.OfType<Border>()
            .Select(b =>
            {
                var topLeft = b.TranslatePoint(default, window) ?? throw new InvalidOperationException("The disc is not in the window.");
                return (Label: ((TextBlock)b.Child!).Text, Rect: new Rect(topLeft, b.Bounds.Size));
            })
            .ToList();

        Assert.True(discs.Count > 1, $"{where}: the radial drew {discs.Count} disc(s).");
        foreach (var (label, rect) in discs)
        {
            Assert.True(rect.Width >= ThemeVisuals.PhoneMinTarget && rect.Height >= ThemeVisuals.PhoneMinTarget, $"{where}: '{label}' is {rect.Width:0.#} dp, under 48 dp.");
            Assert.True(
                rect.X >= 0 && rect.Y >= 0 && rect.Right <= window.Width && rect.Bottom <= window.Height,
                $"{where}: '{label}' at {rect} leaves the {window.Width:0}x{window.Height:0} window.");
        }

        for (var i = 0; i < discs.Count; i++)
        {
            for (var j = i + 1; j < discs.Count; j++)
            {
                var (a, b) = (discs[i].Rect, discs[j].Rect);
                var between = Point.Distance(a.Center, b.Center);
                var clear = between - (a.Width / 2) - (b.Width / 2);
                Assert.True(
                    clear >= RadialGeometry.MinGapDp - layoutRounding,
                    $"{where}: '{discs[i].Label}' and '{discs[j].Label}' are {clear:0.#} dp apart; they need {RadialGeometry.MinGapDp} dp.");
            }
        }
    }

    [AvaloniaTheory]
    [InlineData(412, 915)]
    [InlineData(360, 800)]
    public void No_two_discs_intersect_and_every_disc_stays_in_the_window(double width, double height)
    {
        ThemedFrames.Apply("void");
        var sectors = AndroidSettings.DefaultRadialSectors;
        var view = new RadialMenuView(sectors, new RadialGeometry(sectors));
        Canvas.SetLeft(view, width / 2);
        Canvas.SetTop(view, height / 2);
        var window = new Window { Content = new Canvas { Children = { view } }, Width = width, Height = height };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        AssertSeparateDiscsInside(view, window, $"{width:0}x{height:0}");
        window.Close();
    }

    [AvaloniaFact]
    public void A_long_sector_list_shrinks_the_discs_and_keeps_each_label_inside_its_disc()
    {
        ThemedFrames.Apply("void");
        // Fifteen sectors take the discs down to about 48 dp, the most that still fits the 320 dp menu.
        string[] sectors =
        [
            .. AndroidSettings.DefaultRadialSectors,
            "Vault", "Mail", "Calendar", "Settings", "Observatory", "Constellation", "Time Machine", "Psych Ward",
        ];
        var view = new RadialMenuView(sectors, new RadialGeometry(sectors));
        Canvas.SetLeft(view, 180);
        Canvas.SetTop(view, 400);
        var window = new Window { Content = new Canvas { Children = { view } }, Width = 360, Height = 800 };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        AssertSeparateDiscsInside(view, window, "15 sectors at 360x800");
        var discs = view.Children.OfType<Border>().ToList();
        Assert.Equal(sectors.Length + 1, discs.Count);
        Assert.Contains(discs, d => d.Bounds.Width < RadialGeometry.PreferredSectorDiameterDp);
        Assert.All(discs, d =>
        {
            // The laid-out text, not the label's arranged slot, which the disc clamps to its own size.
            var label = (TextBlock)d.Child!;
            var text = label.TextLayout;
            Assert.True(
                text.Height <= d.Bounds.Height && text.Width <= d.Bounds.Width,
                $"'{label.Text}' needs {text.Width:0.#}x{text.Height:0.#} dp, more than its {d.Bounds.Width:0.#} dp disc.");
        });
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData("void", 412, 915)]
    [InlineData("paper", 412, 915)]
    [InlineData("void", 360, 800)]
    [InlineData("paper", 360, 800)]
    public void Radial_frames_at_both_phone_widths(string theme, double width, double height)
    {
        ThemedFrames.Apply(theme);
        var sectors = AndroidSettings.DefaultRadialSectors;
        var view = new RadialMenuView(sectors, new RadialGeometry(sectors));
        Canvas.SetLeft(view, width / 2);
        Canvas.SetTop(view, height * 0.6);
        var screen = new Canvas { Children = { view } };
        screen.Bind(Panel.BackgroundProperty, screen.GetResourceObservable("Bazaar.brush.color.background.base"));
        ThemedFrames.Save(screen, $"radial-{theme}-{width:0}", width, height, () => view.Highlight(RadialSlot.ForSector("Approvals"), dictating: false));
    }
}
