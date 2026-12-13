using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Bazaar.Client.Motion;

namespace Bazaar.Client.Theme.Avalonia.Tests;

/// <summary>
/// The theme step the Windows, Android and Linux heads share (doc 101 section 1, doc 100 section 5). Each head calls
/// <see cref="HeadTheme.Apply"/> at start and on a live switch, and <see cref="HeadTheme.FollowReducedMotion"/> with its OS flag. The
/// heads' own lines around these calls (Windows Program.cs, Android App.axaml.cs) are verified by build only.
/// </summary>
public class HeadThemeTests
{
    private static readonly Func<string, string?> _noEnvironment = _ => null;

    private static Color BackgroundColour(Application app)
    {
        Assert.True(app.TryGetResource("Bazaar.brush.color.background.base", app.ActualThemeVariant, out var brush));
        return Assert.IsType<ISolidColorBrush>(brush, exactMatch: false).Color;
    }

    [Fact]
    public void The_environment_beats_the_flag_which_beats_the_preference()
    {
        Assert.Equal("paper", HeadTheme.ResolveName(["--theme", "graphite"], name => name == HeadTheme.EnvironmentVariable ? " paper " : null, "void"));
        Assert.Equal("graphite", HeadTheme.ResolveName(["--theme", "graphite"], _noEnvironment, "paper"));
        Assert.Equal("graphite", HeadTheme.ResolveName(["--theme=graphite"], _noEnvironment, "paper"));
        Assert.Equal("paper", HeadTheme.ResolveName([], _noEnvironment, "paper"));
        Assert.Equal(BundledThemes.Default, HeadTheme.ResolveName([], _noEnvironment));
        Assert.Equal(BundledThemes.Default, HeadTheme.ResolveName(["--theme"], _ => "  ", " "));
    }

    [AvaloniaFact]
    public void After_the_head_step_the_tokens_and_the_fluent_keys_resolve()
    {
        var app = Application.Current!;
        var log = new List<string>();

        var applied = HeadTheme.Apply(app, HeadTheme.ResolveName([], _noEnvironment, "Paper"), log.Add);

        Assert.Equal("paper", applied);
        Assert.Equal("paper", HeadTheme.Current);
        Assert.Equal("Paper", ThemeApplier.AppliedThemeName(app));
        Assert.Empty(log);
        Assert.True(app.TryGetResource("Bazaar.brush.color.background.base", app.ActualThemeVariant, out var background));
        Assert.IsType<SolidColorBrush>(background);
        Assert.True(app.TryGetResource("ButtonBackground", app.ActualThemeVariant, out var button));
        Assert.NotNull(button);
        Assert.Single(app.Styles.OfType<BazaarControlStyles>());
    }

    [AvaloniaFact]
    public void An_unknown_or_missing_name_logs_and_applies_void()
    {
        var app = Application.Current!;
        var log = new List<string>();

        Assert.Equal("void", HeadTheme.Apply(app, "sepia", log.Add));
        Assert.Equal("void", HeadTheme.Apply(app, null, log.Add));

        Assert.Equal(2, log.Count);
        Assert.Contains("Unknown theme 'sepia'", log[0], StringComparison.Ordinal);
        Assert.Equal("Void", ThemeApplier.AppliedThemeName(app));
    }

    [AvaloniaFact]
    public void An_imported_theme_setting_gives_void_without_a_warning_until_import_is_wired()
    {
        var app = Application.Current!;
        HeadTheme.Apply(app, "paper", _ => { });
        var log = new List<string>();

        Assert.Equal("void", HeadTheme.Apply(app, " Imported ", log.Add));

        Assert.Empty(log);
        Assert.Equal("Void", ThemeApplier.AppliedThemeName(app));
    }

    [AvaloniaFact]
    public void Without_an_application_the_name_is_only_normalised()
    {
        Assert.Equal("graphite", HeadTheme.Apply(null, " Graphite ", _ => { }));
    }

    [AvaloniaFact]
    public void A_live_switch_recolours_a_shown_view()
    {
        var app = Application.Current!;
        HeadTheme.Apply(app, "void", _ => { });
        var surface = new Border();
        surface.Bind(Border.BackgroundProperty, surface.GetResourceObservable("Bazaar.brush.color.background.base"));
        var window = new Window { Content = surface, Width = 200, Height = 100 };
        window.Show();
        var before = Assert.IsType<ISolidColorBrush>(surface.Background, exactMatch: false).Color;
        Assert.Equal(BackgroundColour(app), before);

        HeadTheme.Apply(app, "paper", _ => { });

        var after = Assert.IsType<ISolidColorBrush>(surface.Background, exactMatch: false).Color;
        Assert.NotEqual(before, after);
        Assert.Equal(BackgroundColour(app), after);
        Assert.Single(app.Resources.MergedDictionaries.OfType<ResourceDictionary>(), d => d.ContainsKey("Bazaar.brush.color.background.base"));
        window.Close();
    }

    [AvaloniaFact]
    public void The_os_reduced_motion_flag_reaches_the_control_styles_until_disposed()
    {
        var app = Application.Current!;
        HeadTheme.Apply(app, "void", _ => { });
        var reduced = true;
        var source = new PolledOsReducedMotionSource(() => reduced);
        var posted = 0;

        var follower = HeadTheme.FollowReducedMotion(app, source, action =>
        {
            posted++;
            action();
        });
        Assert.True(Assert.Single(app.Styles.OfType<BazaarControlStyles>()).ReducedMotion);

        reduced = false;
        source.Refresh();
        Assert.Equal(1, posted);
        Assert.False(Assert.Single(app.Styles.OfType<BazaarControlStyles>()).ReducedMotion);

        // A theme switch keeps the preference.
        reduced = true;
        source.Refresh();
        HeadTheme.Apply(app, "paper", _ => { });
        Assert.True(Assert.Single(app.Styles.OfType<BazaarControlStyles>()).ReducedMotion);

        follower.Dispose();
        reduced = false;
        source.Refresh();
        Assert.Equal(2, posted);
        Assert.True(Assert.Single(app.Styles.OfType<BazaarControlStyles>()).ReducedMotion);
        ThemeApplier.SetReducedMotion(app, false);
    }
}
