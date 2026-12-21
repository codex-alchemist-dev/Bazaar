using System.Globalization;
using Bazaar.Client.Settings;

namespace Bazaar.Client.Shell;

/// <summary>
/// The shell layout settings of doc 100 section 3.6: <c>client.compact_width_px</c> (the window width under which the shell shows one
/// column at a time; default 1200, floor 600) and <c>client.status_bar</c> (whether the status bar shows; default true). Both are
/// install-scope rows that each person may edit for their own client, with no approval (doc 100 section 3.6); the head keeps them in
/// its local client settings file.
/// </summary>
public static class ShellLayoutSettings
{
    /// <summary>The compact/wide breakpoint in px.</summary>
    public const string CompactWidthKey = "client.compact_width_px";

    /// <summary>Whether the status bar shows.</summary>
    public const string StatusBarKey = "client.status_bar";

    /// <summary>The shipped breakpoint (owner, 2026-11-12).</summary>
    public const int DefaultCompactWidth = 1200;

    /// <summary>The lowest breakpoint a person can set; a smaller value is raised to it.</summary>
    public const int MinCompactWidth = 600;

    /// <summary>
    /// Both settings with their shipped defaults. The desktop heads register them beside <see cref="VisualSettings.Definitions"/>; the
    /// phone has no columns, so it leaves them out.
    /// </summary>
    public static IReadOnlyList<ClientSettingDefinition> Definitions { get; } =
    [
        new(CompactWidthKey, DefaultCompactWidth.ToString(CultureInfo.InvariantCulture)),
        new(StatusBarKey, "true", ["true", "false"]),
    ];

    /// <summary>The breakpoint a stored value gives: a whole number of px, at least <see cref="MinCompactWidth"/>; anything else gives the default.</summary>
    public static int ParseCompactWidth(string? value) =>
        int.TryParse(value?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int width)
            ? Math.Max(width, MinCompactWidth)
            : DefaultCompactWidth;

    /// <summary>Whether a stored value shows the status bar: only <c>false</c> hides it.</summary>
    public static bool ParseStatusBar(string? value) => !string.Equals(value?.Trim(), "false", StringComparison.OrdinalIgnoreCase);
}
