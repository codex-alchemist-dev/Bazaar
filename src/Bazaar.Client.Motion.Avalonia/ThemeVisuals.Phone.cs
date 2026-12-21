using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;

namespace Bazaar.Client.Motion.Avalonia;

/// <summary>
/// The phone variants of the shared blocks (doc 101 section 6.1; doc 93 "Desktop and phone split"). Phone views read only the phone type
/// tokens (<c>font.size.phone.*</c>, <c>font.lineheight.phone.body</c>: body 15 on a 22 line, small 12, headings 22 and 18) and every
/// control is at least <see cref="PhoneMinTarget"/> square. Phone buttons keep the pressed fill and show no hover fill, because a touch
/// screen has no hover and a hover fill sticks after a tap. Nothing here brings desktop density, key hints or a focus ring to the phone.
/// </summary>
public static partial class ThemeVisuals
{
    /// <summary>The smallest touch target on the phone, in dp (doc 93 "Targets": 48 dp minimum). A floor, not a token: never smaller.</summary>
    public const double PhoneMinTarget = 48;

    /// <summary>
    /// Marks a subtree as phone UI (inherited). The phone shell sets it on itself, so a shared view placed in a phone page (the chat) takes
    /// its phone profile: the phone type tokens, 48 dp targets, no hover and no key hints (doc 101 section 6.1). Default false: desktop.
    /// </summary>
    public static readonly AttachedProperty<bool> IsPhoneProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("IsPhone", typeof(ThemeVisuals), defaultValue: false, inherits: true);

    /// <summary>True when <paramref name="control"/> sits in phone UI (<see cref="IsPhoneProperty"/>).</summary>
    public static bool GetIsPhone(Control control)
    {
        ArgumentNullException.ThrowIfNull(control);
        return control.GetValue(IsPhoneProperty);
    }

    /// <summary>Marks (true) or unmarks (false) <paramref name="control"/> and its descendants as phone UI.</summary>
    public static void SetIsPhone(Control control, bool value)
    {
        ArgumentNullException.ThrowIfNull(control);
        control.SetValue(IsPhoneProperty, value);
    }

    /// <summary>The phone body size (doc 93: body 15/22 on phone; token <c>font.size.phone.body</c>).</summary>
    public const double PhoneBodySize = 15;

    /// <summary>The phone body line height (token <c>font.lineheight.phone.body</c>).</summary>
    public const double PhoneBodyLineHeight = 22;

    /// <summary>The phone small size (doc 93: small 12; token <c>font.size.phone.small</c>).</summary>
    public const double PhoneSmallSize = 12;

    /// <summary>The phone section heading size (doc 93: headings 22 and 18; token <c>font.size.phone.heading</c>).</summary>
    public const double PhoneHeadingSize = 18;

    /// <summary>The phone screen title size (token <c>font.size.phone.title</c>).</summary>
    public const double PhoneTitleSize = 22;

    /// <summary>A phone screen title, such as the shell's "Bazaar": 22, Space Grotesk bold, primary text.</summary>
    public static TextBlock PhoneTitle(string text) =>
        Text(text, "font.family.heading", "font.size.phone.title", PhoneTitleSize, FontWeight.Bold, "color.text.primary");

    /// <summary>A phone section heading, such as a board column: 18, Space Grotesk medium, primary text.</summary>
    public static TextBlock PhoneHeading(string text) =>
        Text(text, "font.family.heading", "font.size.phone.heading", PhoneHeadingSize, FontWeight.Medium, "color.text.primary");

    /// <summary>Phone running text: 15 on a 22 line, Inter regular, primary text, wrapped and capped at the reading measure.</summary>
    public static TextBlock PhoneBody(string text)
    {
        var body = Text(text, "font.family.ui", "font.size.phone.body", PhoneBodySize, FontWeight.Normal, "color.text.primary");
        PhoneLines(body);
        body.HorizontalAlignment = HorizontalAlignment.Left;
        Measure(body);
        return body;
    }

    /// <summary>Phone metadata (a count, a time, "No cards"): 12, Inter regular, muted text.</summary>
    public static TextBlock PhoneSmall(string text) =>
        Text(text, "font.family.ui", "font.size.phone.small", PhoneSmallSize, FontWeight.Normal, "color.text.muted");

    /// <summary>
    /// <see cref="StatePill"/> at the phone small size: a state as a word plus a dot in the state's <c>color.health.*</c> colour inside a
    /// quiet outline, never colour alone (doc 93 "Colour").
    /// </summary>
    public static Border PhoneStatePill(string word, PillState state)
    {
        var pair = "color.health." + state.ToString().ToLowerInvariant();
        var dot = new Ellipse { VerticalAlignment = VerticalAlignment.Center, Width = PhoneSmallSize * _dotShare, Height = PhoneSmallSize * _dotShare };
        ThemeBinding.BindBrush(dot, Shape.FillProperty, pair + ".background");
        ThemeBinding.BindLength(dot, "font.size.phone.small", size => dot.Width = dot.Height = size * _dotShare);
        var label = new TextBlock { Text = word, FontSize = PhoneSmallSize, FontWeight = FontWeight.Medium, VerticalAlignment = VerticalAlignment.Center };
        ThemeBinding.BindLength(label, "font.size.phone.small", size => label.FontSize = size);
        ThemeBinding.BindBrush(label, TextBlock.ForegroundProperty, "color.text.primary");
        var content = new StackPanel { Orientation = Orientation.Horizontal, Children = { dot, label } };
        ThemeBinding.BindLength(content, "space.xs", x => content.Spacing = x + (x / 2));
        var pill = new Border
        {
            Child = content,
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        ThemeBinding.BindBrush(pill, Border.BorderBrushProperty, "color.border.default");
        FullyRound(pill);
        PadPill(pill);
        AutomationProperties.SetName(pill, word);
        return pill;
    }

    /// <summary>Gives <paramref name="text"/> the phone body size and line height from the tokens, live.</summary>
    public static TextBlock PhoneBodyType(TextBlock text)
    {
        ArgumentNullException.ThrowIfNull(text);
        text.FontSize = PhoneBodySize;
        ThemeBinding.BindLength(text, "font.size.phone.body", s => text.FontSize = s);
        PhoneLines(text);
        return text;
    }

    /// <summary>
    /// A quiet phone button: the theme's default button at the phone body size, at least <see cref="PhoneMinTarget"/> square, with the
    /// control radius, the pressed fill and no hover fill.
    /// </summary>
    public static Button PhoneSecondary(Button button)
    {
        ArgumentNullException.ThrowIfNull(button);
        PhoneButton(button);
        // The rest fill and edge stand in for the hover ones, so a tap leaves nothing lit; the pressed fill stays (doc 93: no hover).
        Follow(button, "color.surface.raised", "ButtonBackgroundPointerOver");
        Follow(button, "color.border.default", "ButtonBorderBrushPointerOver");
        return button;
    }

    /// <summary>
    /// The phone screen's primary action: the accent fill with on-accent text, the pressed accent step, no hover step, the phone body
    /// size and at least <see cref="PhoneMinTarget"/> square. It adds the theme's <c>primary</c> style class. One per screen.
    /// </summary>
    public static Button PhonePrimary(Button button)
    {
        ArgumentNullException.ThrowIfNull(button);
        if (!button.Classes.Contains("primary")) button.Classes.Add("primary");

        // The primary class paints its presenter from the AccentButton* keys and the plain template from the Button* keys, so both sets
        // are overridden for this button only. Hover takes the rest colour; pressed keeps its own step.
        Follow(button, "color.accent.default", "ButtonBackground", "ButtonBorderBrush", "ButtonBackgroundPointerOver", "ButtonBorderBrushPointerOver",
            "AccentButtonBackgroundPointerOver", "AccentButtonBorderBrushPointerOver");
        Follow(button, "color.accent.pressed", "ButtonBackgroundPressed", "ButtonBorderBrushPressed");
        Follow(button, "color.text.on.accent", "ButtonForeground", "ButtonForegroundPointerOver", "ButtonForegroundPressed", "AccentButtonForegroundPointerOver");
        button.FontWeight = FontWeight.SemiBold;
        PhoneButton(button);
        return button;
    }

    // The phone body size on the label, the 48 dp floor both ways, the control radius and the large space on the sides.
    private static void PhoneButton(Button button)
    {
        button.MinHeight = PhoneMinTarget;
        button.MinWidth = PhoneMinTarget;
        button.FontSize = PhoneBodySize;
        button.VerticalContentAlignment = VerticalAlignment.Center;
        button.HorizontalContentAlignment = HorizontalAlignment.Center;
        ThemeBinding.BindLength(button, "font.size.phone.body", s => button.FontSize = s);
        ThemeBinding.BindLength(button, "radius.sm", r => button.CornerRadius = new CornerRadius(r));
        ThemeBinding.BindLength(button, "space.lg", h => button.Padding = new Thickness(h, 0));
    }

    private static void PhoneLines(TextBlock text)
    {
        text.LineHeight = PhoneBodyLineHeight;
        ThemeBinding.BindLength(text, "font.lineheight.phone.body", h => text.LineHeight = h);
    }
}
