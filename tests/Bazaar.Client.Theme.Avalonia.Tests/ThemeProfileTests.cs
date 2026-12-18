using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;

namespace Bazaar.Client.Theme.Avalonia.Tests;

/// <summary>
/// The phone profile (doc 93 "Desktop and phone split"): Android gets the tokens, the variant and the Fluent mapping, but none of the
/// desktop-only control styles: no hover state, no focus ring, no 32 px button row and no tab strip height. Pressed fills stay.
/// </summary>
public class ThemeProfileTests
{
    private static BazaarControlStyles Installed() => Assert.Single(Application.Current!.Styles.OfType<BazaarControlStyles>());

    private static IEnumerable<Style> Styles(BazaarControlStyles set) => set.OfType<Style>();

    private static bool Mentions(Style style, string text) => style.Selector?.ToString()?.Contains(text, StringComparison.Ordinal) == true;

    private static bool Sets(Style style, AvaloniaProperty property) => style.Setters.OfType<Setter>().Any(setter => setter.Property == property);

    [AvaloniaFact]
    public void The_phone_profile_installs_tokens_without_hover_focus_ring_or_desktop_heights()
    {
        var app = Application.Current!;

        HeadTheme.Apply(app, "void", _ => { }, ThemeProfile.Phone);

        var set = Installed();
        Assert.Equal(ThemeProfile.Phone, set.Profile);
        Assert.True(app.TryGetResource("Bazaar.brush.color.text.primary", app.ActualThemeVariant, out var text));
        Assert.IsType<SolidColorBrush>(text);
        Assert.True(app.TryGetResource("ButtonBackground", app.ActualThemeVariant, out _));
        Assert.DoesNotContain(Styles(set), style => Mentions(style, ":pointerover"));
        Assert.DoesNotContain(Styles(set), style => Mentions(style, ":focus-visible"));
        Assert.DoesNotContain(Styles(set), style => Sets(style, Control.FocusAdornerProperty));
        Assert.DoesNotContain(Styles(set), style => Sets(style, Layoutable.MinHeightProperty) && Mentions(style, "TabItem"));
        Assert.DoesNotContain(Styles(set), style => Mentions(style, "ToolTip"));
        Assert.DoesNotContain(Styles(set), style => Mentions(style, "Button") && Sets(style, TemplatedControl.PaddingProperty));
        Assert.Contains(Styles(set), style => Mentions(style, ":pressed"));
    }

    [AvaloniaFact]
    public void A_phone_button_keeps_fluent_padding_and_the_stock_focus_adorner()
    {
        var app = Application.Current!;
        HeadTheme.Apply(app, "void", _ => { }, ThemeProfile.Phone);
        var plain = new Button { Content = "Approve" };
        var window = new Window { Content = plain };
        window.Show();
        var spaceMd = double.Parse(BundledThemes.Load("void").Tokens["space.md"], System.Globalization.CultureInfo.InvariantCulture);
        var desktopPadding = new Thickness(spaceMd, 5, spaceMd, 6);

        Assert.NotEqual(desktopPadding, plain.Padding);
        Assert.IsNotType<Panel>(plain.FocusAdorner?.Build());
        window.Close();
    }

    [AvaloniaFact]
    public void The_desktop_profile_is_the_default_and_keeps_every_style()
    {
        var app = Application.Current!;

        HeadTheme.Apply(app, "void", _ => { });

        var set = Installed();
        Assert.Equal(ThemeProfile.Desktop, set.Profile);
        Assert.Contains(Styles(set), style => Mentions(style, ":pointerover"));
        Assert.Contains(Styles(set), style => Mentions(style, ":focus-visible"));
        Assert.Contains(Styles(set), style => Mentions(style, "Button") && Sets(style, TemplatedControl.PaddingProperty));
    }

    [AvaloniaFact]
    public void A_reduced_motion_change_and_a_theme_switch_keep_the_phone_profile()
    {
        var app = Application.Current!;
        HeadTheme.Apply(app, "void", _ => { }, ThemeProfile.Phone);

        ThemeApplier.SetReducedMotion(app, true);
        Assert.Equal(ThemeProfile.Phone, Installed().Profile);
        Assert.True(Installed().ReducedMotion);

        HeadTheme.Apply(app, "paper", _ => { }, ThemeProfile.Phone);
        Assert.Equal(ThemeProfile.Phone, Installed().Profile);
        ThemeApplier.SetReducedMotion(app, false);
    }
}
