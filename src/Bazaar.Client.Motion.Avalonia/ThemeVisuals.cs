using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Bazaar.Client.Motion.Avalonia;

/// <summary>
/// The few building blocks every screen shares (docs/design/93 "Type, spacing and shape", work package 7 "Apply to screens"): a screen
/// title, a section heading, a small section label, muted text, a tile, a pill and the primary button. Each one takes its colours,
/// spacing and radii from theme tokens through <see cref="ThemeBinding"/>, so a theme switch restyles every screen live and no view
/// holds a colour of its own.
/// </summary>
public static class ThemeVisuals
{
    /// <summary>The screen title size (docs/design/93 type scale: headings 22 and 18).</summary>
    public const double TitleSize = 22;

    /// <summary>The section heading size (docs/design/93 type scale).</summary>
    public const double HeadingSize = 18;

    /// <summary>A screen title, such as "Create your company": 22, semibold, primary text.</summary>
    public static TextBlock Title(string text)
    {
        var title = new TextBlock { Text = text, FontSize = TitleSize, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        ThemeBinding.BindBrush(title, TextBlock.ForegroundProperty, "color.text.primary");
        return title;
    }

    /// <summary>A section heading inside a screen: 18, semibold, primary text.</summary>
    public static TextBlock Heading(string text)
    {
        var heading = new TextBlock { Text = text, FontSize = HeadingSize, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        ThemeBinding.BindBrush(heading, TextBlock.ForegroundProperty, "color.text.primary");
        return heading;
    }

    /// <summary>
    /// A small label that names a group (a dashboard section, a form group, a field): the small size, semibold, in the secondary text
    /// colour, so it reads as structure and leaves the figures and inputs to carry the eye.
    /// </summary>
    public static TextBlock Label(string text)
    {
        var label = new TextBlock { Text = text, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        ThemeBinding.BindLength(label, "font.size.small", size => label.FontSize = size);
        ThemeBinding.BindBrush(label, TextBlock.ForegroundProperty, "color.text.secondary");
        return label;
    }

    /// <summary>Body text in the secondary colour: hints, explanations, empty states and status lines.</summary>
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
    /// A tile: a group of related content with a hairline border, the medium radius and the large padding, on the surface colour. Tiles
    /// sit on the base background or inside a pane card; they never nest.
    /// </summary>
    public static Border Tile(Control child)
    {
        var tile = new Border { Child = child, BorderThickness = new Thickness(1) };
        ThemeBinding.BindBrush(tile, Border.BackgroundProperty, "color.background.surface");
        ThemeBinding.BindBrush(tile, Border.BorderBrushProperty, "color.border.default");
        ThemeBinding.BindRadius(tile, "radius.md");
        ThemeBinding.BindLength(tile, "space.lg", pad => tile.Padding = new Thickness(pad));
        return tile;
    }

    /// <summary>
    /// A pill: short text on a token colour pair, such as a role, a state or a count. The text carries the meaning, so colour is never the
    /// only signal (docs/design/93 "Colour").
    /// </summary>
    /// <param name="text">The words in the pill.</param>
    /// <param name="pair">The token pair without its suffix, such as <c>color.badge.agent</c> or <c>color.health.failing</c>.</param>
    public static Border Pill(string text, string pair)
    {
        ArgumentNullException.ThrowIfNull(pair);
        var label = new TextBlock { Text = text, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        ThemeBinding.BindLength(label, "font.size.small", size => label.FontSize = size);
        ThemeBinding.BindBrush(label, TextBlock.ForegroundProperty, pair + ".text");
        var pill = new Border { Child = label, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
        ThemeBinding.BindBrush(pill, Border.BackgroundProperty, pair + ".background");
        ThemeBinding.BindRadius(pill, "radius.sm");
        // Side padding from the small space; a hairline of height above and below keeps the pill on the text line.
        ThemeBinding.BindLength(pill, "space.sm", h => pill.Padding = new Thickness(h, 1));
        return pill;
    }

    /// <summary>
    /// Makes <paramref name="button"/> the screen's primary action: the accent colour with base-coloured text, in every state the Fluent
    /// template draws (rest, pointer over, pressed), and the control radius. One primary button per screen or form.
    /// </summary>
    public static Button Primary(Button button)
    {
        ArgumentNullException.ThrowIfNull(button);
        // The Fluent template paints its presenter from these resource keys in each state, so the button's own resources override them
        // for this button only; a local Background would be replaced on hover.
        string[] backgrounds = ["ButtonBackground", "ButtonBackgroundPointerOver", "ButtonBackgroundPressed"];
        string[] foregrounds = ["ButtonForeground", "ButtonForegroundPointerOver", "ButtonForegroundPressed"];
        // Writing the button's resources raises a resource change on the button, which makes both observables report again; writing
        // only a changed brush ends that loop after one round.
        button.GetResourceObservable("Bazaar.brush.color.accent.default").Subscribe(new Observer(value =>
        {
            if (value is IBrush brush) Put(button, [.. backgrounds, "ButtonBorderBrush", "ButtonBorderBrushPointerOver"], brush);
        }));
        button.GetResourceObservable("Bazaar.brush.color.background.base").Subscribe(new Observer(value =>
        {
            if (value is IBrush brush) Put(button, foregrounds, brush);
        }));
        button.FontWeight = FontWeight.SemiBold;
        ThemeBinding.BindLength(button, "radius.sm", r => button.CornerRadius = new CornerRadius(r));
        Pad(button);
        return button;
    }

    /// <summary>A secondary action beside a primary one: the Fluent button with the control radius and the same side padding.</summary>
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

    // The large space on the sides and the small space above and below: a 36 px comfortable target with body text (doc 93 targets).
    private static void Pad(Button button)
    {
        double h = 0, v = 0;
        void Apply() => button.Padding = new Thickness(h, v);
        ThemeBinding.BindLength(button, "space.lg", x => { h = x; Apply(); });
        ThemeBinding.BindLength(button, "space.sm", x => { v = x; Apply(); });
    }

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
