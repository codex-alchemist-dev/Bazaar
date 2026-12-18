using System.Globalization;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Bazaar.Client.Fonts;

namespace Bazaar.Client.Theme.Avalonia;

/// <summary>
/// Applies a validated theme to a running Avalonia application (doc 93 Themes, doc 100 section 4). It builds one
/// <see cref="ResourceDictionary"/> holding the token resources (the keys <see cref="AvaloniaThemeGenerator.Entries"/> describes:
/// <c>Bazaar.&lt;token&gt;</c>, and <c>Bazaar.brush.&lt;token&gt;</c> for colours), the derived schemaVersion 3 tokens a theme does
/// not carry (<see cref="ThemeTokenFallbacks"/>), and the stock Fluent resource keys mapped onto those tokens. It swaps that one
/// dictionary into <c>Application.Resources.MergedDictionaries</c>, sets <see cref="Application.RequestedThemeVariant"/> from the
/// theme's base background, and installs <see cref="BazaarControlStyles"/> after the Fluent theme in <c>Application.Styles</c>.
/// <c>DynamicResource</c> consumers and every stock control update live; a second apply replaces the first, never stacks.
/// </summary>
public static class ThemeApplier
{
    /// <summary>
    /// Applies <paramref name="theme"/> to <paramref name="app"/>: replaces any dictionary and style set an earlier apply installed,
    /// and sets the Fluent variant. <paramref name="profile"/> picks the control styles: the desktop set by default, or the phone set
    /// without hover, focus ring and desktop control heights (<see cref="ThemeProfile.Phone"/>).
    /// </summary>
    public static void Apply(Application app, ThemeDefinition theme, ThemeProfile profile = ThemeProfile.Desktop)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(theme);
        var tokens = ThemeTokenFallbacks.Resolve(theme);
        var dark = IsDark(theme);
        var dictionary = new BazaarThemeResources(theme.Name, tokens, profile);
        AddTokens(dictionary, tokens);
        FluentResources.AddTo(dictionary, tokens, dark);

        // Default control text takes the Fluent variant, so the variant follows the theme's base background. Without this a dark
        // theme on a light system variant draws black text on a dark surface.
        app.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        var merged = app.Resources.MergedDictionaries;
        for (var i = merged.Count - 1; i >= 0; i--)
        {
            if (merged[i] is BazaarThemeResources)
            {
                merged.RemoveAt(i);
            }
        }

        merged.Add(dictionary);
        InstallStyles(app, tokens, profile);
    }

    /// <summary>
    /// Records the reduced-motion preference from outside the theme (the operating system setting or the person's motion level,
    /// doc 93) for <paramref name="app"/> and rebuilds the control styles of the applied theme. Reduced motion holds when either
    /// this or the theme's <c>reducedMotion</c> token asks for it; the preference survives later theme switches.
    /// </summary>
    public static void SetReducedMotion(Application app, bool reduced)
    {
        ArgumentNullException.ThrowIfNull(app);
        _reducedMotion.AddOrUpdate(app, new StrongBox<bool>(reduced));
        if (app.Resources.MergedDictionaries.OfType<BazaarThemeResources>().LastOrDefault() is { } applied)
        {
            InstallStyles(app, applied.Tokens, applied.Profile);
        }
    }

    private static readonly ConditionalWeakTable<Application, StrongBox<bool>> _reducedMotion = [];

    private static void InstallStyles(Application app, IReadOnlyDictionary<string, string> tokens, ThemeProfile profile)
    {
        var reduced = _reducedMotion.TryGetValue(app, out var box) && box.Value;
        var styles = new BazaarControlStyles(tokens, reduced, profile);
        for (var i = app.Styles.Count - 1; i >= 0; i--)
        {
            if (app.Styles[i] is BazaarControlStyles)
            {
                app.Styles.RemoveAt(i);
            }
        }

        app.Styles.Add(styles);
    }

    /// <summary>
    /// The display name (<see cref="ThemeDefinition.Name"/>, for example "Void") of the theme <paramref name="app"/> shows now, or
    /// null when no theme was applied. Not the lower-case setting value a head stores.
    /// </summary>
    public static string? AppliedThemeName(Application app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return app.Resources.MergedDictionaries.OfType<BazaarThemeResources>().LastOrDefault()?.ThemeName;
    }

    /// <summary>
    /// The token resources alone, exactly the keys and types <see cref="AvaloniaThemeGenerator.Generate"/> writes as XAML: Color and
    /// SolidColorBrush for colours, FontFamily, double for lengths, numbers and durations, string for choices, bool for flags.
    /// </summary>
    public static ResourceDictionary BuildTokenResources(ThemeDefinition theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        var dictionary = new ResourceDictionary();
        foreach (var entry in AvaloniaThemeGenerator.Entries(theme))
        {
            AddEntry(dictionary, entry);
        }

        return dictionary;
    }

    /// <summary>
    /// The full dictionary <see cref="Apply"/> installs: the token resources, the derived schemaVersion 3 tokens and the mapped Fluent
    /// keys.
    /// </summary>
    public static ResourceDictionary Build(ThemeDefinition theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        var tokens = ThemeTokenFallbacks.Resolve(theme);
        var dictionary = new BazaarThemeResources(theme.Name, tokens, ThemeProfile.Desktop);
        AddTokens(dictionary, tokens);
        FluentResources.AddTo(dictionary, tokens, IsDark(theme));
        return dictionary;
    }

    /// <summary>The stock Fluent resource keys the applier maps onto Bazaar tokens.</summary>
    public static IReadOnlyList<string> FluentKeys { get; } = BuildFluentKeys();

    /// <summary>Dark when the theme's base background is darker than mid grey, else light, so default control text contrasts with it.</summary>
    public static ThemeVariant VariantFor(ThemeDefinition theme) => IsDark(theme) ? ThemeVariant.Dark : ThemeVariant.Light;

    /// <summary>True when the theme's base background is darker than mid grey.</summary>
    public static bool IsDark(ThemeDefinition theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        var colour = Color.Parse(AvaloniaThemeGenerator.AvaloniaColour(theme.Tokens["color.background.base"]));
        var luminance = ((0.2126 * colour.R) + (0.7152 * colour.G) + (0.0722 * colour.B)) / 255.0;
        return luminance < 0.5;
    }

    // The generator's entries for every token the theme carries, then the derived tokens it lacks, in the same key scheme.
    private static void AddTokens(ResourceDictionary dictionary, IReadOnlyDictionary<string, string> tokens)
    {
        var theme = new ThemeDefinition(ThemeTokens.SchemaVersion, string.Empty, ThemeBase.Dark, tokens);
        foreach (var entry in AvaloniaThemeGenerator.Entries(theme))
        {
            AddEntry(dictionary, entry);
        }

        foreach (var fallback in ThemeTokenFallbacks.All)
        {
            if (!dictionary.ContainsKey(AvaloniaThemeGenerator.KeyPrefix + fallback.Name))
            {
                var value = tokens[fallback.Name];
                AddEntry(dictionary, new AvaloniaThemeEntry(fallback.Name, fallback.Kind, fallback.Kind == TokenKind.Colour ? AvaloniaThemeGenerator.AvaloniaColour(value) : value));
            }
        }
    }

    private static void AddEntry(ResourceDictionary dictionary, AvaloniaThemeEntry entry)
    {
        switch (entry.Kind)
        {
            case TokenKind.Colour:
                var colour = Color.Parse(entry.Value);
                dictionary[entry.Key] = colour;
                dictionary[entry.BrushKey!] = new SolidColorBrush(colour);
                break;
            case TokenKind.FontFamily:
                // Bundled families resolve to the client's own font files (doc 101 section 5); other names pass through to the OS.
                dictionary[entry.Key] = BazaarFonts.Resolve(entry.Value);
                break;
            case TokenKind.Length:
            case TokenKind.Number:
            case TokenKind.Duration:
                dictionary[entry.Key] = double.Parse(entry.Value, NumberStyles.Float, CultureInfo.InvariantCulture);
                break;
            case TokenKind.Choice:
                dictionary[entry.Key] = entry.Value;
                break;
            case TokenKind.Flag:
                dictionary[entry.Key] = entry.Value == "True";
                break;
        }
    }

    private static string[] BuildFluentKeys()
    {
        var dictionary = new ResourceDictionary();
        FluentResources.AddTo(dictionary, ThemeTokenFallbacks.Resolve(BundledThemes.Load(BundledThemes.Default)), dark: true);
        return [.. dictionary.Keys.Cast<object>().Select(k => (string)k).Order(StringComparer.Ordinal)];
    }

    /// <summary>The marker type of the dictionary an apply installs, so the next apply finds and replaces it.</summary>
    private sealed class BazaarThemeResources(string themeName, IReadOnlyDictionary<string, string> tokens, ThemeProfile profile) : ResourceDictionary
    {
        public string ThemeName { get; } = themeName;

        public IReadOnlyDictionary<string, string> Tokens { get; } = tokens;

        public ThemeProfile Profile { get; } = profile;
    }
}
