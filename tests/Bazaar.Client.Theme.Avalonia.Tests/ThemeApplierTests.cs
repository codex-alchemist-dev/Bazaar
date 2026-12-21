using System.Xml.Linq;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.VisualTree;

namespace Bazaar.Client.Theme.Avalonia.Tests;

public class ThemeApplierTests
{
    private static object Lookup(Application app, string key)
    {
        Assert.True(app.TryGetResource(key, app.ActualThemeVariant, out var value), $"{key} missing");
        return value!;
    }

    private static Color BrushColour(object? brush) => Assert.IsType<ISolidColorBrush>(brush, exactMatch: false).Color;

    [AvaloniaTheory]
    [InlineData("void", true)]
    [InlineData("graphite", true)]
    [InlineData("paper", false)]
    public void The_fluent_variant_follows_the_base_background(string name, bool dark)
    {
        var app = Application.Current!;

        ThemeApplier.Apply(app, BundledThemes.Load(name));

        Assert.Equal(dark ? ThemeVariant.Dark : ThemeVariant.Light, app.RequestedThemeVariant);
        Assert.Equal(dark ? ThemeVariant.Dark : ThemeVariant.Light, ThemeApplier.VariantFor(BundledThemes.Load(name)));
    }

    [AvaloniaTheory]
    [InlineData("void")]
    [InlineData("graphite")]
    [InlineData("paper")]
    public void Every_token_derived_token_and_fluent_key_resolves(string name)
    {
        var app = Application.Current!;
        ThemeApplier.Apply(app, BundledThemes.Load(name));

        foreach (var spec in ThemeTokens.Required)
        {
            Lookup(app, "Bazaar." + spec.Name);
        }

        foreach (var fallback in ThemeTokenFallbacks.All)
        {
            var value = Lookup(app, "Bazaar." + fallback.Name);
            if (fallback.Kind == TokenKind.Colour)
            {
                Assert.IsType<Color>(value);
                Assert.IsType<SolidColorBrush>(Lookup(app, "Bazaar.brush." + fallback.Name));
            }
        }

        Assert.NotEmpty(ThemeApplier.FluentKeys);
        foreach (var key in ThemeApplier.FluentKeys)
        {
            Lookup(app, key);
        }
    }

    [AvaloniaFact]
    public void Every_mapped_fluent_key_is_a_stock_fluent_key_of_the_same_kind()
    {
        // The stock theme, unmerged with anything of ours: a key Fluent 12.2.1 does not define, or defines with another type, would
        // silently do nothing.
        var fluent = new FluentTheme();
        var mapped = ThemeApplier.Build(BundledThemes.Load("void"));
        var problems = new List<string>();
        foreach (var key in ThemeApplier.FluentKeys)
        {
            if (!fluent.TryGetResource(key, ThemeVariant.Dark, out var stock) || stock is null)
            {
                problems.Add(key + ": not a Fluent resource");
                continue;
            }

            Assert.True(mapped.TryGetResource(key, ThemeVariant.Dark, out var ours));
            if (!SameKind(stock, ours!))
            {
                problems.Add($"{key}: Fluent {stock.GetType().Name}, ours {ours!.GetType().Name}");
            }
        }

        Assert.True(problems.Count == 0, string.Join('\n', problems));
    }

    private static bool SameKind(object stock, object ours) => (stock, ours) switch
    {
        (IBrush, IBrush) => true,
        (Color, Color) => true,
        (Thickness, Thickness) => true,
        (CornerRadius, CornerRadius) => true,
        (double, double) => true,
        (FontFamily, FontFamily) => true,
        (FontWeight, FontWeight) => true,
        _ => false,
    };

    [AvaloniaFact]
    public void A_live_switch_restyles_an_existing_button_without_rebuilding_the_view()
    {
        var app = Application.Current!;
        ThemeApplier.Apply(app, BundledThemes.Load("void"));
        var button = new Button { Content = "Send" };
        var window = new Window { Content = button };
        window.Show();
        var before = BrushColour(button.Background);

        ThemeApplier.Apply(app, BundledThemes.Load("paper"));

        var after = BrushColour(button.Background);
        Assert.NotEqual(before, after);
        Assert.Equal(BrushColour(Lookup(app, "Bazaar.brush.color.surface.raised")), after);
        window.Close();
    }

    [AvaloniaFact]
    public void A_second_apply_replaces_the_first_dictionary_and_style_set()
    {
        var app = Application.Current!;
        ThemeApplier.Apply(app, BundledThemes.Load("graphite"));
        ThemeApplier.Apply(app, BundledThemes.Load("paper"));
        ThemeApplier.Apply(app, BundledThemes.Load("void"));

        Assert.Single(app.Styles.OfType<BazaarControlStyles>());
        Assert.Equal("Void", ThemeApplier.AppliedThemeName(app));
        Assert.Equal(Colors.Black, Assert.IsType<Color>(Lookup(app, "Bazaar.color.background.base")));
        Assert.IsType<FluentTheme>(app.Styles[app.Styles.Count - 2], exactMatch: false);
    }

    [AvaloniaTheory]
    [InlineData("void")]
    [InlineData("paper")]
    public void Primary_buttons_fill_with_the_accent_and_text_on_accent(string name)
    {
        var app = Application.Current!;
        var theme = BundledThemes.Load(name);
        ThemeApplier.Apply(app, theme);
        var button = new Button { Content = "Create", Classes = { ThemeStyleClasses.Primary } };
        var window = new Window { Content = button };
        window.Show();

        Assert.Equal(Color.Parse(theme.Tokens["color.accent.default"]), BrushColour(button.Background));
        var onAccent = BrushColour(button.Foreground);
        Assert.Equal(BrushColour(Lookup(app, "Bazaar.brush.color.text.on.accent")), onAccent);
        window.Close();
    }

    [AvaloniaFact]
    public void A_selected_list_row_shows_the_accent_bar_and_an_unselected_row_does_not()
    {
        var app = Application.Current!;
        ThemeApplier.Apply(app, BundledThemes.Load("void"));
        var list = new ListBox { ItemsSource = new[] { "one", "two" }, SelectedIndex = 1 };
        var window = new Window { Content = list, Width = 300, Height = 200 };
        window.Show();
        var presenters = list.GetVisualDescendants().OfType<ListBoxItem>()
            .Select(i => i.GetVisualDescendants().OfType<ContentPresenter>().First(p => p.Name == "PART_ContentPresenter"))
            .ToArray();

        Assert.Equal(2, presenters.Length);
        Assert.Equal(3, presenters[1].BorderThickness.Left);
        Assert.Equal(BrushColour(Lookup(app, "Bazaar.brush.color.accent.default")), BrushColour(presenters[1].BorderBrush));
        Assert.Equal(Colors.Transparent, BrushColour(presenters[0].BorderBrush));
        window.Close();
    }

    [AvaloniaFact]
    public void Reduced_motion_installs_no_transitions()
    {
        var theme = BundledThemes.Load("void");
        var reduced = theme with { Tokens = new Dictionary<string, string>(theme.Tokens) { ["reducedMotion"] = "true" } };

        var normal = new BazaarControlStyles(ThemeTokenFallbacks.Resolve(theme));
        var still = new BazaarControlStyles(ThemeTokenFallbacks.Resolve(reduced));

        Assert.Equal(TimeSpan.FromMilliseconds(80), normal.HoverDuration);
        Assert.Contains(normal.OfType<Style>(), s => s.Setters.OfType<Setter>().Any(x => x.Property == Animatable.TransitionsProperty));
        Assert.True(still.ReducedMotion);
        Assert.Equal(TimeSpan.Zero, still.HoverDuration);
        Assert.DoesNotContain(still.OfType<Style>(), s => s.Setters.OfType<Setter>().Any(x => x.Property == Animatable.TransitionsProperty));
    }

    [AvaloniaFact]
    public void An_outside_reduced_motion_preference_drops_transitions_and_survives_a_theme_switch()
    {
        var app = Application.Current!;
        ThemeApplier.Apply(app, BundledThemes.Load("void"));

        ThemeApplier.SetReducedMotion(app, true);
        Assert.True(Assert.Single(app.Styles.OfType<BazaarControlStyles>()).ReducedMotion);
        ThemeApplier.Apply(app, BundledThemes.Load("paper"));
        Assert.True(Assert.Single(app.Styles.OfType<BazaarControlStyles>()).ReducedMotion);

        ThemeApplier.SetReducedMotion(app, false);
        Assert.False(Assert.Single(app.Styles.OfType<BazaarControlStyles>()).ReducedMotion);
    }

    [AvaloniaFact]
    public void Hover_transitions_are_built_per_control_and_last_the_hover_duration()
    {
        var app = Application.Current!;
        ThemeApplier.Apply(app, BundledThemes.Load("void"));
        var first = new Button { Content = "a" };
        var second = new Button { Content = "b" };
        var window = new Window { Content = new StackPanel { Children = { first, second } } };
        window.Show();

        Transitions Of(Button b) => b.GetVisualDescendants().OfType<ContentPresenter>().First(p => p.Name == "PART_ContentPresenter").Transitions!;

        Assert.NotNull(Of(first));
        Assert.NotSame(Of(first), Of(second));
        Assert.All(Of(first), t => Assert.Equal(TimeSpan.FromMilliseconds(80), Assert.IsType<BrushTransition>(t).Duration));
        window.Close();
    }

    [AvaloniaFact]
    public void Keyboard_focus_draws_the_focus_ring_and_a_click_does_not()
    {
        var app = Application.Current!;
        var theme = BundledThemes.Load("graphite");
        ThemeApplier.Apply(app, theme);
        var clicked = new Button { Content = "a" };
        var tabbed = new Button { Content = "b" };
        var window = new Window { Content = new StackPanel { Children = { clicked, tabbed } } };
        window.Show();
        ContentPresenter Presenter(Button b) => b.GetVisualDescendants().OfType<ContentPresenter>().First(p => p.Name == "PART_ContentPresenter");

        clicked.Focus(global::Avalonia.Input.NavigationMethod.Pointer);
        Assert.Equal(0, Presenter(clicked).BoxShadow.Count);

        tabbed.Focus(global::Avalonia.Input.NavigationMethod.Tab);
        Assert.Equal(1, Presenter(tabbed).BoxShadow.Count);
        var ring = Presenter(tabbed).BoxShadow[0];
        Assert.Equal(Color.Parse(theme.Tokens["color.accent.default"]), ring.Color);
        Assert.True(ring.IsInset);
        Assert.Equal(1, ring.Spread);
        // The button's border carries the ring colour; its presenter eases to it over the hover duration.
        Assert.Equal(ring.Color, BrushColour(tabbed.BorderBrush));
        Assert.NotEqual(ring.Color, BrushColour(clicked.BorderBrush));
        window.Close();
    }

    [AvaloniaFact]
    public void Top_levels_take_the_ui_font_size_from_the_theme()
    {
        var app = Application.Current!;
        ThemeApplier.Apply(app, BundledThemes.Load("paper"));
        var text = new TextBlock { Text = "hello" };
        var window = new Window { Content = text };
        window.Show();

        Assert.Equal(14, text.FontSize);
        Assert.Equal("Inter", window.FontFamily.Name);
        window.Close();
    }

    [Fact]
    public void Token_resources_have_exactly_the_generated_xaml_keys()
    {
        var theme = BundledThemes.Load("graphite");
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var expected = XDocument.Parse(AvaloniaThemeGenerator.Generate(theme)).Root!.Elements()
            .Select(e => (string?)e.Attribute(x + "Key")).OfType<string>().Order(StringComparer.Ordinal).ToArray();

        var actual = ThemeApplier.BuildTokenResources(theme).Keys.Cast<object>().Select(k => (string)k).Order(StringComparer.Ordinal).ToArray();

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Missing_schema_3_tokens_are_derived_and_present_ones_are_kept()
    {
        var theme = BundledThemes.Load("void");
        var tokens = new Dictionary<string, string>(theme.Tokens);
        foreach (var fallback in ThemeTokenFallbacks.All)
        {
            tokens.Remove(fallback.Name);
        }

        tokens["color.surface.raised"] = "#123456";
        var resolved = ThemeTokenFallbacks.Resolve(theme with { Tokens = tokens });

        Assert.Equal("#123456", resolved["color.surface.raised"]);
        Assert.Equal(theme.Tokens["color.accent.default"], resolved["color.focus.ring"]);
        Assert.Equal(theme.Tokens["material.fallback.sheet"], resolved["color.surface.overlay"]);
        Assert.Equal("44", resolved["layout.listrow.height"]);
        Assert.All(ThemeTokenFallbacks.All, f => Assert.True(resolved.ContainsKey(f.Name), f.Name));

        var dictionary = ThemeApplier.Build(theme with { Tokens = tokens });
        Assert.True(dictionary.TryGetResource("Bazaar.brush.color.surface.raised", null, out var raised));
        Assert.Equal(Color.Parse("#123456"), BrushColour(raised));
    }

    [Theory]
    [InlineData("void")]
    [InlineData("graphite")]
    [InlineData("paper")]
    public void Derived_text_on_accent_and_danger_text_stay_readable(string name)
    {
        var theme = BundledThemes.Load(name);
        var tokens = new Dictionary<string, string>(theme.Tokens);
        tokens.Remove("color.text.on.accent");
        tokens.Remove("color.text.danger");
        var resolved = ThemeTokenFallbacks.Resolve(theme with { Tokens = tokens });

        Assert.True(Contrast(resolved["color.text.on.accent"], resolved["color.accent.default"]) >= 4.5);
        Assert.True(Contrast(resolved["color.text.danger"], resolved["color.background.surface"]) >= 4.5);
    }

    [Fact]
    public void A_pale_failing_fill_still_gives_readable_danger_text()
    {
        var theme = BundledThemes.Load("paper");
        var tokens = new Dictionary<string, string>(theme.Tokens)
        {
            ["color.health.failing.background"] = "#FDE2E2",
            ["color.background.surface"] = "#FFFFFF",
        };
        tokens.Remove("color.text.danger");

        var resolved = ThemeTokenFallbacks.Resolve(theme with { Tokens = tokens });

        Assert.True(Contrast(resolved["color.text.danger"], "#FFFFFF") >= 4.5);
    }

    private static double Contrast(string a, string b)
    {
        static double L(Color c)
        {
            static double Ch(byte v)
            {
                var s = v / 255.0;
                return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
            }

            return (0.2126 * Ch(c.R)) + (0.7152 * Ch(c.G)) + (0.0722 * Ch(c.B));
        }

        var (x, y) = (L(Color.Parse(a)), L(Color.Parse(b)));
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }
}
