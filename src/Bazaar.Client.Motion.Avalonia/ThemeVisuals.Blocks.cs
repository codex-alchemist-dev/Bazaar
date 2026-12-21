using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;

namespace Bazaar.Client.Motion.Avalonia;

/// <summary>A state a <see cref="ThemeVisuals.StatePill"/> shows; each maps to the <c>color.health.*</c> pair of the same name.</summary>
public enum PillState
{
    /// <summary>Working as expected (<c>color.health.healthy</c>).</summary>
    Healthy,

    /// <summary>Working, but worse than it should (<c>color.health.degraded</c>).</summary>
    Degraded,

    /// <summary>Not working (<c>color.health.failing</c>).</summary>
    Failing,

    /// <summary>Coming back after a failure (<c>color.health.recovering</c>).</summary>
    Recovering,

    /// <summary>Held on purpose (<c>color.health.frozen</c>).</summary>
    Frozen,

    /// <summary>No signal yet (<c>color.health.unobserved</c>).</summary>
    Unobserved,
}

public static partial class ThemeVisuals
{
    /// <summary>
    /// The width of a member's stroke (the avatar ring, the message-group stroke, the board-card stripe) and of the selection bar on a
    /// list row: 2 px (doc 101 section 1.1).
    /// </summary>
    public const double StrokeWidth = 2;

    /// <summary>Number of explicit hue tokens (<c>color.hue.0</c> to <c>color.hue.11</c>); a member's hue index wraps at this.</summary>
    public const int HueCount = 12;

    /// <summary>The style class <see cref="SetSelected"/> puts on a control that is not a <see cref="ListRow"/>.</summary>
    public const string SelectedClass = "selected";

    // An agent's avatar is a rounded square instead of a circle: its corner radius as a share of the avatar size.
    private const double _agentCornerShare = 0.3;

    // Initials take this share of the avatar size.
    private const double _initialsShare = 0.38;

    // A state dot is about half the caption size across.
    private const double _dotShare = 0.55;

    /// <summary>
    /// A raised card: <c>color.surface.raised</c> with a 1 px <c>color.border.default</c> hairline, the card radius (<c>radius.md</c>)
    /// and the large padding (<c>space.lg</c>). No shadow (doc 101 open question 2: tonal step plus hairline). Never put a card inside
    /// a card.
    /// </summary>
    public static Border RaisedCard(Control child)
    {
        var card = new Border { Child = child, BorderThickness = new Thickness(1) };
        ThemeBinding.BindBrush(card, Border.BackgroundProperty, "color.surface.raised");
        ThemeBinding.BindBrush(card, Border.BorderBrushProperty, "color.border.default");
        ThemeBinding.BindRadius(card, "radius.md");
        ThemeBinding.BindLength(card, "space.lg", pad => card.Padding = new Thickness(pad));
        return card;
    }

    /// <summary>A well sunk into its surface (a code block, a quoted value): <c>color.surface.sunken</c>, the control radius, medium side padding.</summary>
    public static Border Well(Control child)
    {
        var well = new Border { Child = child };
        ThemeBinding.BindBrush(well, Border.BackgroundProperty, "color.surface.sunken");
        ThemeBinding.BindRadius(well, "radius.sm");
        ThemeBinding.BindPadding(well, "space.md", "space.sm");
        return well;
    }

    /// <summary>
    /// A 44 px list row (<see cref="Avalonia.ListRow"/>): an optional leading control (an <see cref="Avatar"/> or an icon), the title, an
    /// optional secondary line and optional trailing meta (a <see cref="Caption"/> or a pill). Select it with <see cref="SetSelected"/>.
    /// </summary>
    public static ListRow ListRow(string title, string? secondary = null, Control? leading = null, Control? trailing = null) =>
        new(title, secondary, leading, trailing);

    /// <summary>
    /// Marks <paramref name="row"/> selected or not. A <see cref="Avalonia.ListRow"/> takes <c>color.state.selected</c> and the accent bar;
    /// any other control gets the <see cref="SelectedClass"/> style class, so a screen's own style can follow.
    /// </summary>
    public static void SetSelected(Control row, bool selected)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (row is ListRow listRow)
        {
            listRow.IsSelected = selected;
            return;
        }

        row.Classes.Set(SelectedClass, selected);
    }

    /// <summary>
    /// A key sequence, such as <c>g d</c> or <c>Esc</c>: JetBrains Mono at the caption size on <c>color.surface.sunken</c>, a 1 px
    /// <c>color.border.subtle</c> hairline, the control radius and tight padding. A single key is drawn at least square.
    /// </summary>
    public static Border KeyChip(string keys)
    {
        var text = new TextBlock
        {
            Text = keys,
            FontSize = CaptionSize,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        BindFamily(text, "font.family.mono");
        ThemeBinding.BindLength(text, "font.size.caption", size => text.FontSize = size);
        ThemeBinding.BindBrush(text, TextBlock.ForegroundProperty, "color.text.primary");
        var chip = new Border { Child = text, BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center };
        ThemeBinding.BindBrush(chip, Border.BackgroundProperty, "color.surface.sunken");
        ThemeBinding.BindBrush(chip, Border.BorderBrushProperty, "color.border.subtle");
        ThemeBinding.BindRadius(chip, "radius.sm");
        ThemeBinding.BindLength(chip, "space.xs", x => chip.Padding = new Thickness(x + (x / 2), x / 4));
        chip.SizeChanged += (_, e) =>
        {
            if (chip.MinWidth != e.NewSize.Height) chip.MinWidth = e.NewSize.Height;
        };
        AutomationProperties.SetName(chip, keys);
        return chip;
    }

    /// <summary>
    /// Key hints on one line, such as "j/k Move   Enter Open": each a <see cref="KeyChip"/> followed by its label in the secondary colour,
    /// the pairs set apart by the large space.
    /// </summary>
    public static StackPanel KeyHintLine(params (string Keys, string Label)[] hints)
    {
        ArgumentNullException.ThrowIfNull(hints);
        var line = new StackPanel { Orientation = Orientation.Horizontal };
        ThemeBinding.BindLength(line, "space.lg", x => line.Spacing = x);
        foreach (var (keys, label) in hints)
        {
            var pair = new StackPanel { Orientation = Orientation.Horizontal };
            ThemeBinding.BindLength(pair, "space.sm", x => pair.Spacing = x);
            pair.Children.Add(KeyChip(keys));
            pair.Children.Add(HintText(label));
            line.Children.Add(pair);
        }

        return line;
    }

    /// <summary>
    /// An empty state: the purpose line (what will appear here, as <see cref="Body"/> text in the secondary colour), then "Press
    /// [keys] to <paramref name="action"/>" with the key in a <see cref="KeyChip"/>. No illustration and no big icon. Without
    /// <paramref name="keys"/> only the purpose line shows.
    /// </summary>
    /// <param name="purpose">What this place is for, such as "Messages in this chat appear here."</param>
    /// <param name="keys">The key sequence of the next action, such as <c>i</c>.</param>
    /// <param name="action">The next action in lower case, such as "write the first message".</param>
    public static StackPanel EmptyState(string purpose, string? keys = null, string? action = null)
    {
        var block = new StackPanel { HorizontalAlignment = HorizontalAlignment.Left };
        ThemeBinding.BindLength(block, "space.md", x => block.Spacing = x);
        var line = Body(purpose);
        ThemeBinding.BindBrush(line, TextBlock.ForegroundProperty, "color.text.secondary");
        block.Children.Add(line);
        if (!string.IsNullOrWhiteSpace(keys))
        {
            var next = new StackPanel { Orientation = Orientation.Horizontal };
            ThemeBinding.BindLength(next, "space.sm", x => next.Spacing = x);
            next.Children.Add(HintText("Press"));
            next.Children.Add(KeyChip(keys));
            if (!string.IsNullOrWhiteSpace(action)) next.Children.Add(HintText("to " + action));
            block.Children.Add(next);
        }

        return block;
    }

    /// <summary>
    /// A state as a word plus colour, never colour alone: a quiet, fully rounded outline (<c>color.border.default</c>) holding a dot in
    /// the state's <c>color.health.*</c> colour and the word in primary text. Quieter than a filled <see cref="Pill"/>, so a list of
    /// states does not shout (doc 101 section 1.1: colour belongs to people).
    /// </summary>
    public static Border StatePill(string word, PillState state)
    {
        var pair = "color.health." + state.ToString().ToLowerInvariant();
        var dot = new Ellipse { VerticalAlignment = VerticalAlignment.Center, Width = CaptionSize * _dotShare, Height = CaptionSize * _dotShare };
        ThemeBinding.BindBrush(dot, Shape.FillProperty, pair + ".background");
        ThemeBinding.BindLength(dot, "font.size.caption", size => dot.Width = dot.Height = size * _dotShare);
        var label = new TextBlock { Text = word, FontSize = LabelSize, FontWeight = FontWeight.Medium, VerticalAlignment = VerticalAlignment.Center };
        ThemeBinding.BindLength(label, "font.size.label", size => label.FontSize = size);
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

    /// <summary>
    /// A member's avatar: their initials (one or two letters) on <c>color.surface.raised</c> inside a 2 px ring in their hue
    /// (<c>color.hue.{hueIndex mod 12}</c>; doc 101 section 1.1), with a 2 px gap between ring and face. People are circles; an agent is
    /// a rounded square, the one quiet mark that tells them apart. The accessible name is the display name.
    /// </summary>
    /// <param name="displayName">The member's display name; the initials come from its first and last words.</param>
    /// <param name="hueIndex">The member's index in the hue family (their Constellation star's hue).</param>
    /// <param name="size">The outer size in device-independent pixels, ring included.</param>
    /// <param name="isAgent">True for an agent member.</param>
    public static Border Avatar(string displayName, int hueIndex, double size, bool isAgent = false)
    {
        ArgumentNullException.ThrowIfNull(displayName);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(size);
        var initials = new TextBlock
        {
            Text = Initials(displayName),
            FontSize = size * _initialsShare,
            FontWeight = FontWeight.Medium,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        BindFamily(initials, "font.family.heading");
        ThemeBinding.BindBrush(initials, TextBlock.ForegroundProperty, "color.text.primary");
        // Ring, gap and face: a very small avatar keeps its ring and loses the face first.
        var innerSize = Math.Max(0, size - (4 * StrokeWidth));
        var face = new Border { Child = initials, CornerRadius = Corner(innerSize, isAgent) };
        ThemeBinding.BindBrush(face, Border.BackgroundProperty, "color.surface.raised");
        var ring = new Border
        {
            Child = face,
            Width = size,
            Height = size,
            BorderThickness = new Thickness(StrokeWidth),
            Padding = new Thickness(StrokeWidth),
            CornerRadius = Corner(size, isAgent),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ThemeBinding.BindBrush(ring, Border.BorderBrushProperty, HueToken(hueIndex));
        AutomationProperties.SetName(ring, displayName);
        return ring;
    }

    /// <summary>The initials an <see cref="Avatar"/> shows: the first letters of the first and last words, upper case; one letter for one word.</summary>
    public static string Initials(string displayName)
    {
        ArgumentNullException.ThrowIfNull(displayName);
        var words = displayName.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return string.Empty;
        var first = FirstLetter(words[0]);
        return words.Length == 1 ? first : first + FirstLetter(words[^1]);
    }

    /// <summary>
    /// A member's name in their hue, medium weight, for a sentence that names them as the actor. Put it in a line of other text, or use
    /// <see cref="Sentence"/>, which builds the whole line.
    /// </summary>
    public static TextBlock MemberName(string displayName, int hueIndex)
    {
        var name = new TextBlock { Text = displayName, FontWeight = FontWeight.Medium, VerticalAlignment = VerticalAlignment.Center };
        ThemeBinding.BindBrush(name, TextBlock.ForegroundProperty, HueToken(hueIndex));
        return name;
    }

    /// <summary>
    /// A member's name as a run in their hue, medium weight, to go inside a text block's inlines. It follows the theme once the text
    /// block that holds it is in a window.
    /// </summary>
    public static Run MemberRun(string displayName, int hueIndex)
    {
        var run = new Run(displayName) { FontWeight = FontWeight.Medium };
        run.Bind(TextElement.ForegroundProperty, run.GetResourceObservable("Bazaar.brush." + HueToken(hueIndex)));
        return run;
    }

    /// <summary>
    /// A sentence that names its actor, such as "Charles asks you to approve the staging deploy": the actor in their hue, the rest in
    /// body text, wrapped at the reading measure.
    /// </summary>
    /// <param name="actor">The actor's display name.</param>
    /// <param name="hueIndex">The actor's hue index.</param>
    /// <param name="rest">The rest of the sentence, without the leading space, such as "asks you to approve the staging deploy".</param>
    public static TextBlock Sentence(string actor, int hueIndex, string rest)
    {
        var line = Body(string.Empty);
        line.Text = null;
        line.Inlines!.Add(MemberRun(actor, hueIndex));
        line.Inlines.Add(new Run(" " + rest));
        return line;
    }

    /// <summary>
    /// A time in words, relative to <paramref name="now"/> (doc 101 section 1.1): "now" within a minute either way (clock skew), "3 min"
    /// under an hour, "2 h" later the same day, "yesterday", the weekday name within the last 7 days ("Tuesday"), else the date ("12 Dec",
    /// with the year when it differs: "12 Dec 2025"). A time more than a minute ahead reads "today", "tomorrow" or its date. Calendar
    /// days are counted in <paramref name="now"/>'s offset. Invariant culture.
    /// </summary>
    public static string RelativeTime(DateTimeOffset when, DateTimeOffset now)
    {
        var age = now - when;
        var local = when.ToOffset(now.Offset);
        if (age.Duration() < TimeSpan.FromMinutes(1)) return "now"; // not motion: a wording threshold for relative times
        if (age < TimeSpan.Zero)
        {
            return (local.Date - now.Date).Days switch
            {
                0 => "today",
                1 => "tomorrow",
                _ => Date(local, now),
            };
        }

        if (age < TimeSpan.FromHours(1)) return ((int)age.TotalMinutes).ToString(CultureInfo.InvariantCulture) + " min"; // not motion: a wording threshold
        var days = (now.Date - local.Date).Days;
        return days switch
        {
            0 => ((int)age.TotalHours).ToString(CultureInfo.InvariantCulture) + " h",
            1 => "yesterday",
            < 7 => local.ToString("dddd", CultureInfo.InvariantCulture),
            _ => Date(local, now),
        };
    }

    // "12 Dec", with the year when it is not the current one.
    private static string Date(DateTimeOffset local, DateTimeOffset now) =>
        local.ToString(local.Year == now.Year ? "d MMM" : "d MMM yyyy", CultureInfo.InvariantCulture);

    /// <summary>The hue token of member <paramref name="hueIndex"/>: <c>color.hue.{hueIndex mod 12}</c>, negative indexes wrapping too.</summary>
    public static string HueToken(int hueIndex) =>
        "color.hue." + (((hueIndex % HueCount) + HueCount) % HueCount).ToString(CultureInfo.InvariantCulture);

    // Secondary text at the small size, for the words beside key chips.
    private static TextBlock HintText(string text)
    {
        var block = new TextBlock { Text = text, FontSize = LabelSize, VerticalAlignment = VerticalAlignment.Center };
        ThemeBinding.BindLength(block, "font.size.small", size => block.FontSize = size);
        ThemeBinding.BindBrush(block, TextBlock.ForegroundProperty, "color.text.secondary");
        return block;
    }

    private static CornerRadius Corner(double size, bool isAgent) => new(isAgent ? size * _agentCornerShare : size / 2);

    private static string FirstLetter(string word)
    {
        foreach (var rune in word.EnumerateRunes())
        {
            if (Rune.IsLetterOrDigit(rune)) return rune.ToString().ToUpperInvariant();
        }

        return string.Empty;
    }
}
