using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Bazaar.Client.Motion.Avalonia;

namespace Bazaar.Client.Chat;

/// <summary>
/// Small pieces the chat draws that the shared building blocks (<see cref="ThemeVisuals"/>) do not have: a quiet outline pill for the
/// role and model badges, the date separator's hairline and text bound to the type ramp. Tokens only. Their type follows
/// <see cref="ChatType"/>, so the same pieces read the phone type tokens inside the phone shell (doc 101 section 6.1).
/// </summary>
internal static class ChatVisuals
{
    /// <summary>See-through but still hit-testable, for a row at rest. Not a theme colour.</summary>
    public static readonly IBrush Clear = new ImmutableSolidColorBrush(Color.FromUInt32(0));

    /// <summary>
    /// A quiet pill: the words in the secondary text colour at the label size inside a 1 px <c>color.border.default</c> outline, fully
    /// rounded and unfilled (doc 101 section 1.1: colour belongs to people, so badges stay neutral).
    /// </summary>
    public static Border QuietPill(TextBlock label)
    {
        label.VerticalAlignment = VerticalAlignment.Center;
        ChatType.Size(label, ChatTypeRole.Label);
        ThemeBinding.BindBrush(label, TextBlock.ForegroundProperty, "color.text.secondary");
        BindFamily(label, "font.family.ui");
        var pill = new Border { Child = label, BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center };
        ThemeBinding.BindBrush(pill, Border.BorderBrushProperty, "color.border.default");
        ThemeBinding.BindLength(pill, "space.sm", h => pill.Padding = new Thickness(h, 0));
        pill.SizeChanged += (_, e) => pill.CornerRadius = new CornerRadius(e.NewSize.Height / 2);
        return pill;
    }

    /// <summary>A 1 px <c>color.border.default</c> line that stretches across its column.</summary>
    public static Border Hairline()
    {
        var line = new Border { Height = 1, VerticalAlignment = VerticalAlignment.Center };
        ThemeBinding.BindBrush(line, Border.BackgroundProperty, "color.border.default");
        return line;
    }

    /// <summary>Binds a text block's family to a family token such as <c>font.family.mono</c>.</summary>
    public static void BindFamily(Control control, string familyToken) =>
        control.Bind(TextBlock.FontFamilyProperty, control.GetResourceObservable("Bazaar." + familyToken));

    /// <summary>A machine value (a cost) in mono at the mono size (phone: the phone small size), in the muted text colour.</summary>
    public static TextBlock MutedMono(string text)
    {
        var mono = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center };
        BindFamily(mono, "font.family.mono");
        ChatType.Size(mono, ChatTypeRole.Mono);
        ThemeBinding.BindBrush(mono, TextBlock.ForegroundProperty, "color.text.muted");
        return mono;
    }

    /// <summary>
    /// A caption (a time, a date separator, "agent", "edited"): the UI face at the caption size (phone: the phone small size), muted text,
    /// as <see cref="ThemeVisuals.Caption"/> draws it on the desktop.
    /// </summary>
    public static TextBlock Caption(string text)
    {
        var caption = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        BindFamily(caption, "font.family.ui");
        ChatType.Size(caption, ChatTypeRole.Caption);
        ThemeBinding.BindBrush(caption, TextBlock.ForegroundProperty, "color.text.muted");
        return caption;
    }
}
