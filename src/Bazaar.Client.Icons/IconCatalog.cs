using System.Collections.Frozen;

namespace Bazaar.Client.Icons;

/// <summary>
/// The geometry of every <see cref="IconKind"/> (docs/design/100 section 4, Icons): SVG path data on a 24 unit grid with about 2 units of
/// padding, meant to be stroked at <see cref="StrokeWidth"/> with round caps and joins and no fill (only <see cref="IsSolid"/> kinds are also
/// filled). The geometry is original to Bazaar and ships in the client, so there is no icon font and no network fetch. A UI layer parses the
/// data once per kind and scales it to the size it draws.
/// </summary>
public static class IconCatalog
{
    /// <summary>The side of the square design grid every path is drawn on.</summary>
    public const double GridSize = 24;

    /// <summary>The stroke width on the design grid; a renderer scales it with the icon, so a 16 unit icon strokes at 1.75 × 16 / 24.</summary>
    public const double StrokeWidth = 1.75;

    private static readonly IReadOnlyList<IconKind> _all = Array.AsReadOnly(Enum.GetValues<IconKind>());

    private static readonly FrozenDictionary<string, IconKind> _byKey =
        _all.ToFrozenDictionary(Key, StringComparer.OrdinalIgnoreCase);

    /// <summary>Every icon kind, in declaration order.</summary>
    public static IReadOnlyList<IconKind> All => _all;

    /// <summary>The stroke width for an icon drawn <paramref name="size"/> units wide.</summary>
    public static double StrokeWidthFor(double size) => StrokeWidth * size / GridSize;

    /// <summary>True for the kinds that are filled as well as stroked (a solid status dot); every other kind is an open line drawing.</summary>
    public static bool IsSolid(IconKind kind) => kind == IconKind.DotFilled;

    /// <summary>A short label for the accessibility tree and tooltips, for example "Pull request".</summary>
    public static string DisplayName(IconKind kind)
    {
        var name = Name(kind);
        var label = new System.Text.StringBuilder(name.Length + 4);
        foreach (var c in name)
        {
            if (char.IsUpper(c) && label.Length > 0)
            {
                label.Append(' ').Append(char.ToLowerInvariant(c));
            }
            else
            {
                label.Append(c);
            }
        }

        return label.ToString();
    }

    /// <summary>The kebab-case key of a kind, for example <c>pull-request</c>, for menus and settings that name an icon in text.</summary>
    public static string Key(IconKind kind) => DisplayName(kind).Replace(' ', '-').ToLowerInvariant();

    /// <summary>Finds the kind whose <see cref="Key"/> is <paramref name="key"/> (case-insensitive).</summary>
    public static bool TryFromKey(string? key, out IconKind kind)
    {
        if (key is not null && _byKey.TryGetValue(key, out kind))
        {
            return true;
        }

        kind = default;
        return false;
    }

    /// <summary>The SVG path data of <paramref name="kind"/> on the 24 unit grid, using absolute commands only.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a defined <see cref="IconKind"/>.</exception>
    public static string PathData(IconKind kind) => kind switch
    {
        // <geometry>
        IconKind.Chat =>
            "M5 4 L19 4 A2 2 0 0 1 21 6 L21 15 A2 2 0 0 1 19 17 L11.5 17 L7.5 20.5 L7.5 17 L5 17 A2 2 0 0 1 3 15 L3 6 A2 2 0 0 1 5 4 Z M7.5 9 L16.5 9 M7.5 12.5 L13 12.5",
        IconKind.Dashboard =>
            "M3 15 A9 9 0 0 1 21 15 M3 19.5 L21 19.5 M12 6 L12 8 M5.64 8.64 L7.05 10.05 M18.36 8.64 L16.95 10.05 M12.88 13.48 L15.25 9.37 M10.25 15 A1.75 1.75 0 1 0 13.75 15 A1.75 1.75 0 1 0 10.25 15 Z",
        IconKind.Board =>
            "M4.25 3 L5.75 3 A1.25 1.25 0 0 1 7 4.25 L7 15.75 A1.25 1.25 0 0 1 5.75 17 L4.25 17 A1.25 1.25 0 0 1 3 15.75 L3 4.25 A1.25 1.25 0 0 1 4.25 3 Z M11.25 3 L12.75 3 A1.25 1.25 0 0 1 14 4.25 L14 19.75 A1.25 1.25 0 0 1 12.75 21 L11.25 21 A1.25 1.25 0 0 1 10 19.75 L10 4.25 A1.25 1.25 0 0 1 11.25 3 Z M18.25 3 L19.75 3 A1.25 1.25 0 0 1 21 4.25 L21 11.75 A1.25 1.25 0 0 1 19.75 13 L18.25 13 A1.25 1.25 0 0 1 17 11.75 L17 4.25 A1.25 1.25 0 0 1 18.25 3 Z",
        IconKind.Constellation =>
            "M2.75 10 A1.25 1.25 0 1 0 5.25 10 A1.25 1.25 0 1 0 2.75 10 Z M8.75 4 A1.25 1.25 0 1 0 11.25 4 A1.25 1.25 0 1 0 8.75 4 Z M11.5 13 A2 2 0 1 0 15.5 13 A2 2 0 1 0 11.5 13 Z M18.75 8 A1.25 1.25 0 1 0 21.25 8 A1.25 1.25 0 1 0 18.75 8 Z M5.25 20 A1.25 1.25 0 1 0 7.75 20 A1.25 1.25 0 1 0 5.25 20 Z M5.59 8.41 L8.41 5.59 M10.82 6.1 L12.41 10.2 M15.88 11.17 L18.22 9.37 M11.38 15.12 L8.09 18.41",
        IconKind.Vault =>
            "M5 3 L19 3 A2 2 0 0 1 21 5 L21 17 A2 2 0 0 1 19 19 L5 19 A2 2 0 0 1 3 17 L3 5 A2 2 0 0 1 5 3 Z M7 19 L7 21 M17 19 L17 21 M7 11 A3.5 3.5 0 1 0 14 11 A3.5 3.5 0 1 0 7 11 Z M10 11 A0.5 0.5 0 1 0 11 11 A0.5 0.5 0 1 0 10 11 Z M17.5 8.5 L17.5 13.5",
        IconKind.Schedule =>
            "M5 5 L19 5 A2 2 0 0 1 21 7 L21 19 A2 2 0 0 1 19 21 L5 21 A2 2 0 0 1 3 19 L3 7 A2 2 0 0 1 5 5 Z M3 10 L21 10 M8 3 L8 7 M16 3 L16 7 M7.5 14 A0.5 0.5 0 1 0 8.5 14 A0.5 0.5 0 1 0 7.5 14 Z M11.5 14 A0.5 0.5 0 1 0 12.5 14 A0.5 0.5 0 1 0 11.5 14 Z M15.5 14 A0.5 0.5 0 1 0 16.5 14 A0.5 0.5 0 1 0 15.5 14 Z M7.5 17.5 A0.5 0.5 0 1 0 8.5 17.5 A0.5 0.5 0 1 0 7.5 17.5 Z M11.5 17.5 A0.5 0.5 0 1 0 12.5 17.5 A0.5 0.5 0 1 0 11.5 17.5 Z",
        IconKind.Roadmap =>
            "M3 18 A2 2 0 1 0 7 18 A2 2 0 1 0 3 18 Z M7 18 C12 18 12 12 17 12 M17 12 L17 3 M17 3.5 L21.5 3.5 L19.75 6 L21.5 8.5 L17 8.5",
        IconKind.Workday =>
            "M5 7 L19 7 A2 2 0 0 1 21 9 L21 18 A2 2 0 0 1 19 20 L5 20 A2 2 0 0 1 3 18 L3 9 A2 2 0 0 1 5 7 Z M9 7 L9 5.5 A1.5 1.5 0 0 1 10.5 4 L13.5 4 A1.5 1.5 0 0 1 15 5.5 L15 7 M3 12.5 L10 12.5 M14 12.5 L21 12.5 M11 11 L13 11 A1 1 0 0 1 14 12 L14 13 A1 1 0 0 1 13 14 L11 14 A1 1 0 0 1 10 13 L10 12 A1 1 0 0 1 11 11 Z",
        IconKind.Skills =>
            "M13.5 3 L5 13.5 L11.5 13.5 L10.5 21 L19 10.5 L12.5 10.5 Z",
        IconKind.Settings =>
            "M10.19 5.24 L10.47 2.88 A9.25 9.25 0 0 1 13.53 2.88 L13.81 5.24 A7 7 0 0 1 15.5 5.94 L17.37 4.47 A9.25 9.25 0 0 1 19.53 6.63 L18.06 8.5 A7 7 0 0 1 18.76 10.19 L21.12 10.47 A9.25 9.25 0 0 1 21.12 13.53 L18.76 13.81 A7 7 0 0 1 18.06 15.5 L19.53 17.37 A9.25 9.25 0 0 1 17.37 19.53 L15.5 18.06 A7 7 0 0 1 13.81 18.76 L13.53 21.12 A9.25 9.25 0 0 1 10.47 21.12 L10.19 18.76 A7 7 0 0 1 8.5 18.06 L6.63 19.53 A9.25 9.25 0 0 1 4.47 17.37 L5.94 15.5 A7 7 0 0 1 5.24 13.81 L2.88 13.53 A9.25 9.25 0 0 1 2.88 10.47 L5.24 10.19 A7 7 0 0 1 5.94 8.5 L4.47 6.63 A9.25 9.25 0 0 1 6.63 4.47 L8.5 5.94 A7 7 0 0 1 10.19 5.24 Z M9 12 A3 3 0 1 0 15 12 A3 3 0 1 0 9 12 Z",
        IconKind.Search =>
            "M4 10.5 A6.5 6.5 0 1 0 17 10.5 A6.5 6.5 0 1 0 4 10.5 Z M15.1 15.1 L20.5 20.5",
        IconKind.Send =>
            "M21 3 L3 10 L10.5 13.5 L14 21 Z M10.5 13.5 L21 3",
        IconKind.Attach =>
            "M18.58 12.66 L13.97 17.26 A5.12 5.12 0 0 1 6.74 10.03 L11.67 5.1 A3.72 3.72 0 0 1 16.93 10.36 L12 15.29 A2.33 2.33 0 0 1 8.71 12 L12.99 7.73",
        IconKind.Bell =>
            "M6.5 9.5 A5.5 5.5 0 0 1 17.5 9.5 L17.5 14 L19.5 17 L4.5 17 L6.5 14 Z M10 19.5 A2 2 0 0 0 14 19.5",
        IconKind.Check =>
            "M4.5 12.5 L9.5 17.5 L19.5 6.5",
        IconKind.Alert =>
            "M10.25 6.12 A2 2 0 0 1 13.75 6.12 L19.84 17.02 A2 2 0 0 1 18.09 20 L5.91 20 A2 2 0 0 1 4.16 17.02 Z M12 9 L12 13.5 M11.5 16.75 A0.5 0.5 0 1 0 12.5 16.75 A0.5 0.5 0 1 0 11.5 16.75 Z",
        IconKind.Clock =>
            "M3 12 A9 9 0 1 0 21 12 A9 9 0 1 0 3 12 Z M12 7 L12 12 L15.5 14",
        IconKind.User =>
            "M8.25 8 A3.75 3.75 0 1 0 15.75 8 A3.75 3.75 0 1 0 8.25 8 Z M4.5 20.5 L4.5 19.5 A5.5 5.5 0 0 1 10 14 L14 14 A5.5 5.5 0 0 1 19.5 19.5 L19.5 20.5",
        IconKind.Agent =>
            "M8 8 L16 8 A3 3 0 0 1 19 11 L19 16 A3 3 0 0 1 16 19 L8 19 A3 3 0 0 1 5 16 L5 11 A3 3 0 0 1 8 8 Z M12 8 L12 5.5 M10.5 4 A1.5 1.5 0 1 0 13.5 4 A1.5 1.5 0 1 0 10.5 4 Z M8.75 12.5 A0.75 0.75 0 1 0 10.25 12.5 A0.75 0.75 0 1 0 8.75 12.5 Z M13.75 12.5 A0.75 0.75 0 1 0 15.25 12.5 A0.75 0.75 0 1 0 13.75 12.5 Z M10 16 L14 16 M2.75 12 L2.75 15 M21.25 12 L21.25 15",
        IconKind.Hash =>
            "M4.5 9 L20 9 M4 15 L19.5 15 M10.5 4 L8.5 20 M15.5 4 L13.5 20",
        IconKind.Link =>
            "M8.11 10.23 L5.64 12.71 A4 4 0 0 0 11.29 18.36 L13.77 15.89 M10.23 8.11 L12.71 5.64 A4 4 0 0 1 18.36 11.29 L15.89 13.77 M9.53 14.47 L14.47 9.53",
        IconKind.Lock =>
            "M6.5 10.5 L17.5 10.5 A2 2 0 0 1 19.5 12.5 L19.5 19 A2 2 0 0 1 17.5 21 L6.5 21 A2 2 0 0 1 4.5 19 L4.5 12.5 A2 2 0 0 1 6.5 10.5 Z M8 10.5 L8 7.5 A4 4 0 0 1 16 7.5 L16 10.5 M12 14.5 L12 17",
        IconKind.More =>
            "M4 12 A1 1 0 1 0 6 12 A1 1 0 1 0 4 12 Z M11 12 A1 1 0 1 0 13 12 A1 1 0 1 0 11 12 Z M18 12 A1 1 0 1 0 20 12 A1 1 0 1 0 18 12 Z",
        IconKind.ChevronLeft =>
            "M14.5 6 L8.5 12 L14.5 18",
        IconKind.ChevronRight =>
            "M9.5 6 L15.5 12 L9.5 18",
        IconKind.ChevronDown =>
            "M6 9.5 L12 15.5 L18 9.5",
        IconKind.Plus =>
            "M12 5 L12 19 M5 12 L19 12",
        IconKind.Close =>
            "M6.5 6.5 L17.5 17.5 M17.5 6.5 L6.5 17.5",
        IconKind.GitBranch =>
            "M4.5 5.5 A2 2 0 1 0 8.5 5.5 A2 2 0 1 0 4.5 5.5 Z M4.5 18.5 A2 2 0 1 0 8.5 18.5 A2 2 0 1 0 4.5 18.5 Z M15.5 7 A2 2 0 1 0 19.5 7 A2 2 0 1 0 15.5 7 Z M6.5 7.5 L6.5 16.5 M17.5 9 L17.5 9.5 A5 5 0 0 1 12.5 14.5 L6.5 14.5",
        IconKind.PullRequest =>
            "M4 5.5 A2 2 0 1 0 8 5.5 A2 2 0 1 0 4 5.5 Z M4 18.5 A2 2 0 1 0 8 18.5 A2 2 0 1 0 4 18.5 Z M16 18.5 A2 2 0 1 0 20 18.5 A2 2 0 1 0 16 18.5 Z M6 7.5 L6 16.5 M18 16.5 L18 9 A3 3 0 0 0 15 6 L10.5 6 M13 3.5 L10.5 6 L13 8.5",
        IconKind.Terminal =>
            "M5 4 L19 4 A2 2 0 0 1 21 6 L21 18 A2 2 0 0 1 19 20 L5 20 A2 2 0 0 1 3 18 L3 6 A2 2 0 0 1 5 4 Z M7 9.5 L10 12 L7 14.5 M12.5 15 L17 15",
        IconKind.Code =>
            "M8 7 L3.5 12 L8 17 M16 7 L20.5 12 L16 17 M13.5 5 L10.5 19",
        IconKind.Approval =>
            "M12 3 L19.5 6 L19.5 11.5 C19.5 16 16.3 19.5 12 21 C7.7 19.5 4.5 16 4.5 11.5 L4.5 6 Z M8.75 12 L11 14.25 L15.25 9.75",
        IconKind.Inbox =>
            "M3 13.5 L6 5 L18 5 L21 13.5 L21 19 A1.5 1.5 0 0 1 19.5 20.5 L4.5 20.5 A1.5 1.5 0 0 1 3 19 Z M3 13.5 L8 13.5 L9.5 16 L14.5 16 L16 13.5 L21 13.5",
        IconKind.Archive =>
            "M4 4 L20 4 A1 1 0 0 1 21 5 L21 7.5 A1 1 0 0 1 20 8.5 L4 8.5 A1 1 0 0 1 3 7.5 L3 5 A1 1 0 0 1 4 4 Z M4.5 8.5 L4.5 18.5 A2 2 0 0 0 6.5 20.5 L17.5 20.5 A2 2 0 0 0 19.5 18.5 L19.5 8.5 M10 12.5 L14 12.5",
        IconKind.Star =>
            "M12 3.25 L14.41 9.43 L21.04 9.81 L15.9 14.02 L17.58 20.44 L12 16.85 L6.42 20.44 L8.1 14.02 L2.96 9.81 L9.59 9.43 Z",
        IconKind.Filter =>
            "M3.5 5 L20.5 5 L14 12.5 L14 18.5 L10 20.5 L10 12.5 Z",
        IconKind.Sparkles =>
            "M10 6.5 Q10.84 12.66 17 13.5 Q10.84 14.34 10 20.5 Q9.16 14.34 3 13.5 Q9.16 12.66 10 6.5 Z M18 3.5 Q18.36 6.14 21 6.5 Q18.36 6.86 18 9.5 Q17.64 6.86 15 6.5 Q17.64 6.14 18 3.5 Z",
        IconKind.Keyboard =>
            "M4.5 6 L19.5 6 A2 2 0 0 1 21.5 8 L21.5 16 A2 2 0 0 1 19.5 18 L4.5 18 A2 2 0 0 1 2.5 16 L2.5 8 A2 2 0 0 1 4.5 6 Z M8 14.5 L16 14.5 M6 10 A0.5 0.5 0 1 0 7 10 A0.5 0.5 0 1 0 6 10 Z M9.75 10 A0.5 0.5 0 1 0 10.75 10 A0.5 0.5 0 1 0 9.75 10 Z M13.5 10 A0.5 0.5 0 1 0 14.5 10 A0.5 0.5 0 1 0 13.5 10 Z M17.25 10 A0.5 0.5 0 1 0 18.25 10 A0.5 0.5 0 1 0 17.25 10 Z M6 14.5 A0.5 0.5 0 1 0 7 14.5 A0.5 0.5 0 1 0 6 14.5 Z M17 14.5 A0.5 0.5 0 1 0 18 14.5 A0.5 0.5 0 1 0 17 14.5 Z",
        IconKind.Circle =>
            "M4 12 A8 8 0 1 0 20 12 A8 8 0 1 0 4 12 Z",
        IconKind.DotFilled =>
            "M7.5 12 A4.5 4.5 0 1 0 16.5 12 A4.5 4.5 0 1 0 7.5 12 Z",
        IconKind.Edit =>
            "M5.11 18.89 L6.02 13.38 L15.22 4.19 A3.25 3.25 0 0 1 19.81 8.78 L10.62 17.98 Z M12.46 6.94 L17.06 11.54",
        IconKind.Trash =>
            "M4 6.5 L20 6.5 M9.5 6.5 L9.5 5 A1.5 1.5 0 0 1 11 3.5 L13 3.5 A1.5 1.5 0 0 1 14.5 5 L14.5 6.5 M6 6.5 L6.9 18.6 A2 2 0 0 0 8.9 20.5 L15.1 20.5 A2 2 0 0 0 17.1 18.6 L18 6.5 M10 10.5 L10 16.5 M14 10.5 L14 16.5",
        IconKind.ExternalLink =>
            "M18 13.5 L18 18.5 A2 2 0 0 1 16 20.5 L5.5 20.5 A2 2 0 0 1 3.5 18.5 L3.5 8 A2 2 0 0 1 5.5 6 L10.5 6 M14 3.5 L20.5 3.5 L20.5 10 M20.5 3.5 L11.5 12.5",
        IconKind.Refresh =>
            "M4 12 A8 8 0 0 1 18.13 6.86 M18.13 3.36 L18.13 6.86 L14.63 6.86 M20 12 A8 8 0 0 1 5.87 17.14 M5.87 20.64 L5.87 17.14 L9.37 17.14",
        IconKind.Sidebar =>
            "M5 4 L19 4 A2 2 0 0 1 21 6 L21 18 A2 2 0 0 1 19 20 L5 20 A2 2 0 0 1 3 18 L3 6 A2 2 0 0 1 5 4 Z M9 4 L9 20 M5.5 8 L6.5 8 M5.5 11 L6.5 11",
        IconKind.PanelRight =>
            "M5 4 L19 4 A2 2 0 0 1 21 6 L21 18 A2 2 0 0 1 19 20 L5 20 A2 2 0 0 1 3 18 L3 6 A2 2 0 0 1 5 4 Z M15 4 L15 20",
        IconKind.Command =>
            "M9 6.5 L9 17.5 M15 6.5 L15 17.5 M6.5 9 L17.5 9 M6.5 15 L17.5 15 M9 6.5 A2.5 2.5 0 1 0 6.5 9 M15 6.5 A2.5 2.5 0 1 1 17.5 9 M15 17.5 A2.5 2.5 0 1 0 17.5 15 M9 17.5 A2.5 2.5 0 1 1 6.5 15",
        // </geometry>
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not a defined icon kind."),
    };

    private static string Name(IconKind kind) =>
        Enum.IsDefined(kind) ? kind.ToString() : throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not a defined icon kind.");
}
