using Avalonia;
using Bazaar.Client.Motion;

namespace Bazaar.Client.Theme.Avalonia;

/// <summary>
/// The theme step every client head runs (doc 101 section 1, doc 93 Themes, doc 100 section 5). It picks a bundled theme name (flag,
/// environment, stored preference, else Void) and installs it with <see cref="ThemeApplier"/> before the first view is built, so every
/// <c>Bazaar.*</c> token and mapped Fluent key resolves; a live switch calls <see cref="Apply"/> again and every
/// <c>DynamicResource</c> consumer and stock control recolours. <see cref="FollowReducedMotion"/> feeds the operating system's
/// reduced-motion flag to the control styles. Unknown names fall back to Void and are logged. One process runs one head, so the name
/// applied last is kept here for the head to read.
/// </summary>
public static class HeadTheme
{
    /// <summary>Environment variable that overrides the flag and the preference.</summary>
    public const string EnvironmentVariable = "BAZAAR_THEME";

    /// <summary>The command-line flag, as <c>--theme name</c> or <c>--theme=name</c>.</summary>
    public const string Flag = "--theme";

    /// <summary>
    /// The <c>client.theme</c> value for an imported theme file. Theme import is not wired yet, so it gives the default without a warning,
    /// as <c>VisualSettings.LoadTheme</c> does.
    /// </summary>
    public const string Imported = "imported";

    /// <summary>The name of the theme applied last (a bundled setting value such as <c>void</c>), or null before any apply.</summary>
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

    /// <summary>
    /// Applies the bundled theme called <paramref name="name"/> (case-insensitive) to <paramref name="app"/>. An unknown or empty name
    /// logs and applies Void; <see cref="Imported"/> applies Void without a log. Returns the name actually applied; with no application
    /// nothing is installed and the name is only normalised. <paramref name="profile"/> picks the control styles: Desktop for Linux
    /// and Windows, Phone for Android (<see cref="ThemeProfile"/>).
    /// </summary>
    public static string Apply(Application? app, string? name, Action<string> log, ThemeProfile profile = ThemeProfile.Desktop)
    {
        ArgumentNullException.ThrowIfNull(log);
        var normalised = name?.Trim().ToLowerInvariant() ?? string.Empty;
        if (normalised == Imported)
        {
            normalised = BundledThemes.Default;
        }
        else if (!BundledThemes.Names.Contains(normalised, StringComparer.Ordinal))
        {
            log($"Unknown theme '{name}'. Using '{BundledThemes.Default}'. Known themes: {string.Join(", ", BundledThemes.Names)}.");
            normalised = BundledThemes.Default;
        }

        if (app is null)
        {
            return normalised;
        }

        ThemeApplier.Apply(app, BundledThemes.Load(normalised), profile);
        Current = normalised;
        return normalised;
    }

    /// <summary>
    /// Keeps the control styles of <paramref name="app"/> on the operating system's reduced-motion flag (doc 101 section 3): applies
    /// <see cref="IOsReducedMotionSource.Current"/> now and again on every change, which may arrive on another thread and is
    /// marshalled with <paramref name="post"/>. Dispose the result to stop following.
    /// </summary>
    public static IDisposable FollowReducedMotion(Application app, IOsReducedMotionSource source, Action<Action> post)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(post);
        ThemeApplier.SetReducedMotion(app, source.Current);
        return new ReducedMotionFollower(app, source, post);
    }

    private sealed class ReducedMotionFollower : IDisposable
    {
        private readonly Application _app;
        private readonly IOsReducedMotionSource _source;
        private readonly Action<Action> _post;

        public ReducedMotionFollower(Application app, IOsReducedMotionSource source, Action<Action> post)
        {
            _app = app;
            _source = source;
            _post = post;
            _source.Changed += OnChanged;
        }

        public void Dispose() => _source.Changed -= OnChanged;

        // The flag is read when the posted action runs, so two quick changes settle on the latest value.
        private void OnChanged(object? sender, EventArgs e) => _post(() => ThemeApplier.SetReducedMotion(_app, _source.Current));
    }
}
