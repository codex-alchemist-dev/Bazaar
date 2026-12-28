namespace Bazaar.Client.Theme.Avalonia;

/// <summary>
/// Style classes the Bazaar control styles define on top of the stock Fluent controls. Add one to a control's
/// <c>Classes</c>; everything else about the look comes from the theme with no per-view work.
/// </summary>
public static class ThemeStyleClasses
{
    /// <summary>On a Button: the one primary action of a surface, filled with the accent and <c>color.text.on.accent</c> text.</summary>
    public const string Primary = "primary";

    /// <summary>On a Button: a borderless toolbar or inline action; only hover and press show a fill.</summary>
    public const string Subtle = "subtle";

    /// <summary>On a Button: a destructive action, quiet fill with <c>color.text.danger</c> text.</summary>
    public const string Danger = "danger";
}
