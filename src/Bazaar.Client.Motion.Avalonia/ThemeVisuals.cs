using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Bazaar.Client.Motion.Avalonia;

/// <summary>
/// The building blocks every screen shares (docs/design/93 "Type, spacing and shape", work package 7; doc 101 section 6). Screens build
/// from these instead of local styling, so they follow the doc 101 section 1.1 direction by construction. This file holds the type ramp
/// (doc 100 section 4, doc 101 sections 2 and 5), the buttons and inputs; <c>ThemeVisuals.Blocks.cs</c> holds surfaces, list rows, key
/// chips, empty states, pills, avatars, member names and relative times. Each block takes its colours, families, sizes, spacing and
/// radii from theme tokens through <see cref="ThemeBinding"/>, so a theme switch restyles every screen live and no view holds a colour
/// of its own. The size constants are what a block shows before a theme is applied (and what the bundled themes set).
/// </summary>
public static partial class ThemeVisuals
{
    /// <summary>The display size, for first-run screen titles (doc 100 type scale: display 28; token <c>font.size.display</c>).</summary>
    public const double DisplaySize = 28;

    /// <summary>The screen title size (doc 100 type scale: title 22; token <c>font.size.title</c>).</summary>
    public const double TitleSize = 22;

    /// <summary>The section heading size (doc 100 type scale: heading 16; token <c>font.size.heading</c>).</summary>
    public const double HeadingSize = 16;

    /// <summary>The body size (token <c>font.size.body</c>).</summary>
    public const double BodySize = 14;

    /// <summary>The label size (token <c>font.size.label</c>).</summary>
    public const double LabelSize = 12;

    /// <summary>The caption size (token <c>font.size.caption</c>).</summary>
    public const double CaptionSize = 11;

    /// <summary>The size of machine values in mono (token <c>font.size.mono</c>).</summary>
    public const double MonoSize = 13;

    /// <summary>The reading measure: message and document text stops at about this many characters per line (doc 101 section 1.1).</summary>
    public const double MeasureCharacters = 72;

    // Inter's average advance over running English text is close to half an em, so 72 characters at 14 px is about 504 px.
    private const double _averageAdvanceEm = 0.5;

    /// <summary>The widest a block of running text at <paramref name="fontSize"/> may be, for the 72-character reading measure.</summary>
    public static double ReadingMeasure(double fontSize) => fontSize * MeasureCharacters * _averageAdvanceEm;

    /// <summary>A first-run screen title, such as "Create your company": 28, Space Grotesk bold, primary text.</summary>
    public static TextBlock Display(string text) =>
        Text(text, "font.family.heading", "font.size.display", DisplaySize, FontWeight.Bold, "color.text.primary");

    /// <summary>A screen title, such as "Sign in": 22, Space Grotesk bold, primary text.</summary>
    public static TextBlock Title(string text) =>
        Text(text, "font.family.heading", "font.size.title", TitleSize, FontWeight.Bold, "color.text.primary");

    /// <summary>A section heading inside a screen: 16, Space Grotesk medium, primary text.</summary>
    public static TextBlock Heading(string text) =>
        Text(text, "font.family.heading", "font.size.heading", HeadingSize, FontWeight.Medium, "color.text.primary");

    /// <summary>
    /// A small label that names a group (a dashboard section, a form group, a field): 12, Inter medium, in the secondary text colour, so
    /// it reads as structure and leaves the figures and inputs to carry the eye. Sentence case as written; never upper-cased.
    /// </summary>
    public static TextBlock Label(string text) =>
        Text(text, "font.family.ui", "font.size.label", LabelSize, FontWeight.Medium, "color.text.secondary");

    /// <summary>A caption: metadata such as a time or a count beside a heading. 11, Inter regular, muted text.</summary>
    public static TextBlock Caption(string text) =>
        Text(text, "font.family.ui", "font.size.caption", CaptionSize, FontWeight.Normal, "color.text.muted");

    /// <summary>
    /// Running text (a message, a description, an explanation): 14, Inter regular, primary text, wrapped and capped at the reading
    /// measure (<see cref="ReadingMeasure"/>), so a wide pane adds margin instead of line length.
    /// </summary>
    public static TextBlock Body(string text)
    {
        var body = Text(text, "font.family.ui", "font.size.body", BodySize, FontWeight.Normal, "color.text.primary");
        // Capped text starts at the left edge of its column; a stretched block would centre itself once the cap applies.
        body.HorizontalAlignment = HorizontalAlignment.Left;
        Measure(body);
        return body;
    }

    /// <summary>A machine value (an id, a hash, a cost, a key sequence) in JetBrains Mono at the mono size, primary text. Never a label.</summary>
    public static TextBlock Mono(string text) =>
        Text(text, "font.family.mono", "font.size.mono", MonoSize, FontWeight.Normal, "color.text.primary");

    /// <summary>Body text in the secondary colour: hints, explanations and status lines.</summary>
    public static TextBlock Muted(string text, bool small = false)
    {
        var muted = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        Mute(muted, small);
        return muted;
    }

    /// <summary>Puts <paramref name="text"/> in the secondary colour, and in the small size when <paramref name="small"/> is set.</summary>
    public static TextBlock Mute(TextBlock text, bool small = false)
    {
        ArgumentNullException.ThrowIfNull(text);
        ThemeBinding.BindBrush(text, TextBlock.ForegroundProperty, "color.text.secondary");
        if (small) ThemeBinding.BindLength(text, "font.size.small", size => text.FontSize = size);
        return text;
    }

    /// <summary>
    /// A tile: a group of related content. Since the schema-v3 surface ladder a tile is a raised card (<see cref="RaisedCard"/>): the
    /// raised surface, a hairline border, the card radius and the large padding. Tiles sit on the base background or on a pane; they
    /// never nest.
    /// </summary>
    public static Border Tile(Control child) => RaisedCard(child);

    /// <summary>
    /// A filled pill: short text on a token colour pair, such as a role or a badge. The text carries the meaning, so colour is never the
    /// only signal (docs/design/93 "Colour"). Fully rounded. For a state use <see cref="StatePill"/>, which stays quieter.
    /// </summary>
    /// <param name="text">The words in the pill.</param>
    /// <param name="pair">The token pair without its suffix, such as <c>color.badge.agent</c> or <c>color.health.failing</c>.</param>
    public static Border Pill(string text, string pair)
    {
        ArgumentNullException.ThrowIfNull(pair);
        var label = new TextBlock { Text = text, FontWeight = FontWeight.Medium, FontSize = LabelSize, VerticalAlignment = VerticalAlignment.Center };
        ThemeBinding.BindLength(label, "font.size.label", size => label.FontSize = size);
        ThemeBinding.BindBrush(label, TextBlock.ForegroundProperty, pair + ".text");
        var pill = new Border { Child = label, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
        ThemeBinding.BindBrush(pill, Border.BackgroundProperty, pair + ".background");
        FullyRound(pill);
        PadPill(pill);
        return pill;
    }

    /// <summary>
    /// Makes <paramref name="button"/> the surface's primary action: the accent fill with <c>color.text.on.accent</c> text, the accent
    /// hover and pressed steps, and the control radius. It also adds the theme's <c>primary</c> style class. One primary button per
    /// screen or form.
    /// </summary>
    public static Button Primary(Button button)
    {
        ArgumentNullException.ThrowIfNull(button);
        if (!button.Classes.Contains("primary")) button.Classes.Add("primary");

        // The Fluent template paints its presenter from these resource keys in each state, so the button's own resources override them
        // for this button only; a local Background would be replaced on hover. Writing the button's resources raises a resource change
        // on the button, which makes the observables report again; writing only a changed brush ends that loop after one round.
        Follow(button, "color.accent.default", "ButtonBackground", "ButtonBorderBrush");
        Follow(button, "color.accent.hover", "ButtonBackgroundPointerOver", "ButtonBorderBrushPointerOver");
        Follow(button, "color.accent.pressed", "ButtonBackgroundPressed", "ButtonBorderBrushPressed");
        Follow(button, "color.text.on.accent", "ButtonForeground", "ButtonForegroundPointerOver", "ButtonForegroundPressed");
        button.FontWeight = FontWeight.SemiBold;
        ThemeBinding.BindLength(button, "radius.sm", r => button.CornerRadius = new CornerRadius(r));
        Pad(button);
        return button;
    }

    /// <summary>A secondary action beside a primary one: the theme's quiet button with the control radius and the same side padding.</summary>
    public static Button Secondary(Button button)
    {
        ArgumentNullException.ThrowIfNull(button);
        ThemeBinding.BindLength(button, "radius.sm", r => button.CornerRadius = new CornerRadius(r));
        Pad(button);
        return button;
    }

    /// <summary>Binds a text box's corner radius to the control radius, so inputs match buttons and tiles.</summary>
    public static TextBox Input(TextBox box)
    {
        ArgumentNullException.ThrowIfNull(box);
        ThemeBinding.BindLength(box, "radius.sm", r => box.CornerRadius = new CornerRadius(r));
        return box;
    }

    // One text block of the ramp: family, size, weight and colour from tokens, wrapped. The constant size shows until a theme is applied.
    private static TextBlock Text(string text, string family, string sizeToken, double size, FontWeight weight, string colour)
    {
        var block = new TextBlock { Text = text, FontSize = size, FontWeight = weight, TextWrapping = TextWrapping.Wrap };
        BindFamily(block, family);
        ThemeBinding.BindLength(block, sizeToken, s => block.FontSize = s);
        ThemeBinding.BindBrush(block, TextBlock.ForegroundProperty, colour);
        return block;
    }

    // The family token resolves to a FontFamily (the bundled files for the three Bazaar families); a missing token leaves the default.
    private static void BindFamily(Control control, string familyToken) =>
        control.Bind(TextBlock.FontFamilyProperty, control.GetResourceObservable("Bazaar." + familyToken));

    // Caps a text block at the reading measure of its own size, so the cap follows a size token change.
    private static void Measure(TextBlock block)
    {
        block.MaxWidth = ReadingMeasure(block.FontSize);
        block.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBlock.FontSizeProperty) block.MaxWidth = ReadingMeasure(block.FontSize);
        };
    }

    // The large space on the sides and the small space above and below: a 36 px comfortable target with body text (doc 93 targets).
    private static void Pad(Button button)
    {
        double h = 0, v = 0;
        void Apply() => button.Padding = new Thickness(h, v);
        ThemeBinding.BindLength(button, "space.lg", x => { h = x; Apply(); });
        ThemeBinding.BindLength(button, "space.sm", x => { v = x; Apply(); });
    }

    // Pills take the small space on the sides and a quarter of it above and below, so they sit on a text line.
    private static void PadPill(Border pill) =>
        ThemeBinding.BindLength(pill, "space.sm", h => pill.Padding = new Thickness(h, h / 4));

    // Full radius: half the height, whatever the content and font size make it.
    private static void FullyRound(Border border) =>
        border.SizeChanged += (_, e) => border.CornerRadius = new CornerRadius(e.NewSize.Height / 2);

    private static void Follow(Button button, string colourToken, params string[] keys) =>
        button.GetResourceObservable("Bazaar.brush." + colourToken).Subscribe(new Observer(value =>
        {
            if (value is IBrush brush) Put(button, keys, brush);
        }));

    private static void Put(Button button, string[] keys, IBrush brush)
    {
        foreach (var key in keys)
        {
            if (!button.Resources.TryGetValue(key, out var current) || !ReferenceEquals(current, brush)) button.Resources[key] = brush;
        }
    }

    private sealed class Observer(Action<object?> onNext) : IObserver<object?>
    {
        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }

        public void OnNext(object? value) => onNext(value);
    }
}
