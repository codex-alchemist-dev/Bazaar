using Avalonia;
using Avalonia.Controls;
using Bazaar.Client.Commands;
using Bazaar.Client.Settings;
using Bazaar.Client.Shell;
using Bazaar.Client.Theme;
using Bazaar.Client.Theme.Avalonia;

namespace Bazaar.Client.Linux;

/// <summary>
/// Applies a bundled theme (Void, Graphite, Paper) to the running Avalonia application (doc 93 Themes, doc 29, doc 100 section 4).
/// The work is <see cref="ThemeApplier"/>'s: one dictionary in <c>Application.Resources.MergedDictionaries</c> with the keys
/// <see cref="AvaloniaThemeGenerator"/> describes (<c>Bazaar.&lt;token&gt;</c>, and <c>Bazaar.brush.&lt;token&gt;</c> for colours) plus
/// the Fluent keys mapped onto them, and the Bazaar control styles; a runtime switch swaps both and <c>DynamicResource</c> consumers
/// and stock controls update live. The name choice (flag, environment, preference) and the Void fallback are
/// <see cref="HeadTheme"/>'s, shared with the Windows and Android heads; this class keeps the Linux entry points.
/// </summary>
public static class LinuxTheme
{
    /// <summary>Environment variable that overrides the flag and the preference.</summary>
    public const string EnvironmentVariable = HeadTheme.EnvironmentVariable;

    /// <summary>The command-line flag, as <c>--theme name</c> or <c>--theme=name</c>.</summary>
    public const string Flag = HeadTheme.Flag;

    /// <summary>The name of the theme applied last (a bundled setting value), or null before any apply.</summary>
    public static string? Current => HeadTheme.Current;

    /// <summary>
    /// Picks the requested theme name: the environment override first, then the flag, then the stored preference, else the default.
    /// The result may still be unknown; <see cref="Apply"/> falls back.
    /// </summary>
    public static string ResolveName(IReadOnlyList<string> args, Func<string, string?> getEnvironmentVariable, string? preference = null) =>
        HeadTheme.ResolveName(args, getEnvironmentVariable, preference);

    /// <summary>Resolves the name from flag and environment and applies it to <see cref="Application.Current"/>. Call once at start.</summary>
    public static string ApplyAtStart(IReadOnlyList<string> args, Func<string, string?> getEnvironmentVariable, Action<string> log, string? preference = null) =>
        Apply(Application.Current, ResolveName(args, getEnvironmentVariable, preference), log);

    /// <summary>
    /// The start-up theme step (doc 93 Themes, doc 30): the person's saved <c>client.theme</c> from <paramref name="settingsFile"/> (the
    /// value Settings and Space t write), unless <c>BAZAAR_THEME</c> or <c>--theme</c> asks for another, applied to
    /// <see cref="Application.Current"/>. A missing or unreadable file gives Void. Returns the name actually applied.
    /// </summary>
    public static string ApplySavedAtStart(IReadOnlyList<string> args, Func<string, string?> getEnvironmentVariable, string settingsFile, Action<string> log) =>
        ApplyAtStart(args, getEnvironmentVariable, log, SavedName(settingsFile, log));

    /// <summary>The <c>client.theme</c> kept in <paramref name="settingsFile"/>, or the shipped default when the file has none.</summary>
    public static string? SavedName(string settingsFile, Action<string> log)
    {
        ArgumentException.ThrowIfNullOrEmpty(settingsFile);
        return new ClientSettingsStore(VisualSettings.Definitions, settingsFile, log).GetValue(ClientThemeSettings.Key);
    }

    /// <summary>
    /// Applies the bundled theme called <paramref name="name"/> (case-insensitive) to <paramref name="app"/>. An unknown name logs
    /// and applies Void. Returns the name actually applied.
    /// </summary>
    public static string Apply(Application? app, string name, Action<string> log)
    {
        ArgumentNullException.ThrowIfNull(name);
        return HeadTheme.Apply(app, name, log);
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
