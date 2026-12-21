using Bazaar.Client.Theme;

namespace Bazaar.Client.Views;

/// <summary>
/// The theme a head uses until the operator or user supplies one (doc 41 section 5). It passes the same validator as any theme
/// file and carries the Void palette (the shipped default, doc 93 Themes) under its own name, so a head without a theme file
/// looks like the default theme.
/// </summary>
public static class BuiltInThemes
{
    /// <summary>The built-in dark theme: the bundled Void theme, named bazaar-dark.</summary>
    public static ThemeDefinition Dark { get; } = BundledThemes.Load(BundledThemes.Default) with { Name = "bazaar-dark" };
}
