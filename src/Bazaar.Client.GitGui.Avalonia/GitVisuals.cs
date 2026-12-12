using Avalonia.Controls;
using Bazaar.Client.Motion.Avalonia;

namespace Bazaar.Client.GitGui;

/// <summary>
/// The theme tokens the Git views use (one theme file drives every head; doc 27, doc 41, doc 101 section 6). The views never use a
/// fixed colour or size: each property binds to its token, so a theme switch restyles them live. A token the active theme does not
/// define leaves the property unset, and it inherits.
/// </summary>
internal static class GitVisuals
{
    internal const string TextPrimary = "color.text.primary";
    internal const string TextSecondary = "color.text.secondary";
    internal const string TextMuted = "color.text.muted";
    internal const string TextDanger = "color.text.danger";
    internal const string TextAccent = "color.text.accent";
    internal const string Border = "color.border.default";

    // Added and removed lines use the health pairs (doc 101 section 6): the marker cell fills with the pair's background and the +/-
    // takes the pair's text colour. The marker and the screen-reader name carry the meaning too, so colour is never the only cue.
    internal const string AddedFill = "color.health.healthy.background";
    internal const string AddedMark = "color.health.healthy.text";
    internal const string RemovedFill = "color.health.failing.background";
    internal const string RemovedMark = "color.health.failing.text";

    /// <summary>Binds <paramref name="block"/>'s text colour to <paramref name="token"/>.</summary>
    internal static TextBlock Themed(TextBlock block, string token)
    {
        ThemeBinding.BindBrush(block, TextBlock.ForegroundProperty, token);
        return block;
    }

    /// <summary>Puts <paramref name="block"/> in the theme's mono family and size, for machine values: line numbers, hashes, branch names.</summary>
    internal static TextBlock Mono(TextBlock block)
    {
        block.Bind(TextBlock.FontFamilyProperty, block.GetResourceObservable("Bazaar.font.family.mono"));
        ThemeBinding.BindLength(block, "font.size.mono", size => block.FontSize = size);
        return block;
    }

    /// <summary>Binds a panel's spacing to a spacing token such as <c>space.sm</c>.</summary>
    internal static T Spaced<T>(T panel, string token)
        where T : StackPanel
    {
        ThemeBinding.BindLength(panel, token, space => panel.Spacing = space);
        return panel;
    }

    /// <summary>A small section label inside a pane ("Files", "Checks"): semibold, the label size, secondary text, with room above it.</summary>
    internal static TextBlock Label(string text)
    {
        var label = new TextBlock { Text = text, FontWeight = Avalonia.Media.FontWeight.SemiBold };
        ThemeBinding.BindLength(label, "font.size.label", size => label.FontSize = size);
        ThemeBinding.BindLength(label, "space.md", space => label.Margin = new Avalonia.Thickness(0, space, 0, 0));
        return Themed(label, TextSecondary);
    }
}
