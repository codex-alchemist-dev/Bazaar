using Avalonia;
using Avalonia.Controls;
using Bazaar.Client.Commands;
using Bazaar.Client.Theme;
using Bazaar.Client.Theme.Avalonia;

namespace Bazaar.Client.Linux;

/// <summary>
/// Applies a bundled theme (Void, Graphite, Paper) to the running Avalonia application (doc 93 Themes, doc 29, doc 100 section 4).
/// The work is <see cref="ThemeApplier"/>'s: one dictionary in <c>Application.Resources.MergedDictionaries</c> with the keys
/// <see cref="AvaloniaThemeGenerator"/> describes (<c>Bazaar.&lt;token&gt;</c>, and <c>Bazaar.brush.&lt;token&gt;</c> for colours) plus
/// the Fluent keys mapped onto them, and the Bazaar control styles; a runtime switch swaps both and <c>DynamicResource</c> consumers
/// and stock controls update live. This class picks the name (flag, environment, preference) and keeps the one applied last.
/// Unknown names fall back to Void and are logged.
/// </summary>
public static class LinuxTheme
{
    /// <summary>Environment variable that overrides the flag and the preference.</summary>
    public const string EnvironmentVariable = "BAZAAR_THEME";

    /// <summary>The command-line flag, as <c>--theme name</c> or <c>--theme=name</c>.</summary>
    public const string Flag = "--theme";

    /// <summary>The name of the theme applied last (a bundled setting value), or null before any apply.</summary>
    public static string? Current { get; private set; }

    /// <summary>
    /// Picks the requested theme name: the environment override first, then the flag, then the stored preference, else the default.
    /// The result may still be unknown; <see cref="Apply"/> falls back.
    /// </summary>
    public static string ResolveName(IReadOnlyList<string> args, Func<string, string?> getEnvironmentVariable, string? preference = null)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(getEnvironmentVariable);
        if (getEnvironmentVariable(EnvironmentVariable) is { } fromEnvironment && !string.IsNullOrWhiteSpace(fromEnvironment))
        {
            return fromEnvironment.Trim();
        }

        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            if (arg.StartsWith(Flag + "=", StringComparison.Ordinal))
            {
                return arg[(Flag.Length + 1)..].Trim();
            }

            if (arg == Flag && i + 1 < args.Count)
            {
                return args[i + 1].Trim();
            }
        }

        return string.IsNullOrWhiteSpace(preference) ? BundledThemes.Default : preference.Trim();
    }

    /// <summary>Resolves the name from flag and environment and applies it to <see cref="Application.Current"/>. Call once at start.</summary>
    public static string ApplyAtStart(IReadOnlyList<string> args, Func<string, string?> getEnvironmentVariable, Action<string> log, string? preference = null) =>
        Apply(Application.Current, ResolveName(args, getEnvironmentVariable, preference), log);

    /// <summary>
    /// Applies the bundled theme called <paramref name="name"/> (case-insensitive) to <paramref name="app"/>. An unknown name logs
    /// and applies Void. Returns the name actually applied.
    /// </summary>
    public static string Apply(Application? app, string name, Action<string> log)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(log);
        var normalised = name.Trim().ToLowerInvariant();
        if (!BundledThemes.Names.Contains(normalised, StringComparer.Ordinal))
        {
            log($"Unknown theme '{name}'. Using '{BundledThemes.Default}'. Known themes: {string.Join(", ", BundledThemes.Names)}.");
            normalised = BundledThemes.Default;
        }

        if (app is null)
        {
            return normalised;
        }

        ThemeApplier.Apply(app, BundledThemes.Load(normalised));
        Current = normalised;
        return normalised;
    }

    /// <summary>Dark when the theme's base background is darker than mid grey, else light, so default control text contrasts with it.</summary>
    public static Avalonia.Styling.ThemeVariant VariantFor(ThemeDefinition theme) => ThemeApplier.VariantFor(theme);

    /// <summary>Builds the token resource dictionary for a validated theme, with the keys <see cref="AvaloniaThemeGenerator"/> emits.</summary>
    public static ResourceDictionary Build(ThemeDefinition theme) => ThemeApplier.BuildTokenResources(theme);
}

/// <summary>The palette commands that switch the bundled theme at runtime (doc 93). Local commands.</summary>
public static class LinuxThemeCommands
{
    /// <summary>Id of the Void command.</summary>
    public const string VoidId = "theme.void";

    /// <summary>Id of the Graphite command.</summary>
    public const string GraphiteId = "theme.graphite";

    /// <summary>Id of the Paper command.</summary>
    public const string PaperId = "theme.paper";

    /// <summary>The palette entries, one per bundled theme.</summary>
    public static IReadOnlyList<Command> All { get; } =
    [
        new(VoidId, "Theme: Void", "theme void", ["theme", "dark", "black"], CommandSource.Local),
        new(GraphiteId, "Theme: Graphite", "theme graphite", ["theme", "dark", "blue"], CommandSource.Local),
        new(PaperId, "Theme: Paper", "theme paper", ["theme", "light"], CommandSource.Local),
    ];

    /// <summary>Runs a theme command and returns the applied theme name, or null when <paramref name="id"/> is not a theme command.</summary>
    public static string? Run(string id, Application? app, Action<string> log)
    {
        ArgumentNullException.ThrowIfNull(id);
        return id switch
        {
            VoidId => LinuxTheme.Apply(app, "void", log),
            GraphiteId => LinuxTheme.Apply(app, "graphite", log),
            PaperId => LinuxTheme.Apply(app, "paper", log),
            _ => null,
        };
    }
}
