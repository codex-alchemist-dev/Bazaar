using System.Globalization;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Styling;

namespace Bazaar.Client.Theme.Avalonia;

/// <summary>
/// The token-driven control styles the applier installs in <c>Application.Styles</c> after the Fluent theme (doc 100 section 4):
/// type defaults on every top level, quiet buttons with a <c>primary</c> accent variant, list rows with an accent bar, quiet tabs,
/// overlay tool tips and hairline separators. Colours come from the theme dictionary by dynamic resource, so a theme switch restyles
/// live; sizes and the hover duration are read from the theme when the set is built, and the applier rebuilds it on every apply.
/// With <c>reducedMotion</c> the set carries no transitions at all. The <see cref="ThemeProfile.Phone"/> profile leaves out what only
/// a desktop has (doc 93 "Desktop and phone split"): the button padding that makes the 32 px row, every <c>:pointerover</c> state,
/// the tab strip height and type, the tool tip styling and the keyboard focus ring with its adorner replacement.
/// </summary>
public sealed class BazaarControlStyles : Styles
{
    private const string _contentPresenter = "PART_ContentPresenter";

    private readonly IReadOnlyDictionary<string, string> _tokens;

    /// <summary>
    /// Builds the set for resolved tokens (see <see cref="ThemeTokenFallbacks.Resolve"/>). <paramref name="reducedMotion"/> is the
    /// preference from outside the theme (operating system or person); either it or the theme's token removes all transitions.
    /// </summary>
    public BazaarControlStyles(IReadOnlyDictionary<string, string> tokens, bool reducedMotion = false, ThemeProfile profile = ThemeProfile.Desktop)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        _tokens = tokens;
        Profile = profile;
        ReducedMotion = reducedMotion || (tokens.TryGetValue("reducedMotion", out var flag) && flag == "true");
        HoverDuration = ReducedMotion ? TimeSpan.Zero : TimeSpan.FromMilliseconds(N("motion.duration.hover"));
        AddTypography();
        AddButtons();
        AddFields();
        AddLists();
        if (!IsPhone)
        {
            AddTabs();
        }

        AddOverlays();
        if (!IsPhone)
        {
            AddFocusRings();
        }
    }

    /// <summary>The device profile the set was built for.</summary>
    public ThemeProfile Profile { get; }

    private bool IsPhone => Profile == ThemeProfile.Phone;

    /// <summary>True when the theme or the outside preference asks for reduced motion; the set then holds no transitions.</summary>
    public bool ReducedMotion { get; }

    /// <summary>The brush transition length on hover and press, zero under reduced motion.</summary>
    public TimeSpan HoverDuration { get; }

    private static DynamicResourceExtension Resource(string key) => new(key);

    private static DynamicResourceExtension TokenBrush(string token) => new(AvaloniaThemeGenerator.BrushPrefix + token);

    private double N(string token) => double.Parse(_tokens[token], NumberStyles.Float, CultureInfo.InvariantCulture);

    private Style Add(Func<Selector?, Selector> selector, params (AvaloniaProperty Property, object? Value)[] setters)
    {
        var style = new Style(selector);
        foreach (var (property, value) in setters)
        {
            style.Setters.Add(new Setter(property, value));
        }

        Add(style);
        return style;
    }

    // Brush transitions on the given properties, built per control so no instance is shared. None under reduced motion.
    private void AddTransitions(Func<Selector?, Selector> selector, params AvaloniaProperty[] properties)
    {
        if (HoverDuration == TimeSpan.Zero)
        {
            return;
        }

        var duration = HoverDuration;
        var style = new Style(selector);
        style.Setters.Add(new Setter(Animatable.TransitionsProperty, new TransitionsTemplate(() =>
        {
            var transitions = new Transitions();
            foreach (var property in properties)
            {
                transitions.Add(new BrushTransition { Property = property, Duration = duration, Easing = new global::Avalonia.Animation.Easings.CubicEaseOut() });
            }

            return transitions;
        })));
        Add(style);
    }

    private void AddTypography() =>
        Add(
            x => x.Is<TopLevel>(),
            (TemplatedControl.FontFamilyProperty, Resource(AvaloniaThemeGenerator.KeyPrefix + "font.family.ui")),
            (TemplatedControl.FontSizeProperty, Resource(AvaloniaThemeGenerator.KeyPrefix + "font.size.body")));

    private void AddButtons()
    {
        // Fluent's own 5/6 px vertical padding gives the 32 px row height at body size; no MinHeight, so a view's explicit Height
        // still wins. A phone keeps Fluent's padding: its views size touch targets themselves (48 dp, doc 93).
        var button = Add(
            x => x.OfType<Button>(),
            (TemplatedControl.FontWeightProperty, FontWeight.Medium),
            (TemplatedControl.BorderThicknessProperty, new Thickness(1)));
        if (!IsPhone)
        {
            button.Setters.Add(new Setter(TemplatedControl.PaddingProperty, new Thickness(N("space.md"), 5, N("space.md"), 6)));
        }

        AddTransitions(
            x => x.OfType<Button>().Template().OfType<ContentPresenter>().Name(_contentPresenter),
            ContentPresenter.BackgroundProperty,
            ContentPresenter.BorderBrushProperty);

        // primary: the accent fill, in every state the Fluent template knows.
        Add(
            x => x.OfType<Button>().Class(ThemeStyleClasses.Primary),
            (TemplatedControl.BackgroundProperty, Resource("AccentButtonBackground")),
            (TemplatedControl.ForegroundProperty, Resource("AccentButtonForeground")),
            (TemplatedControl.BorderBrushProperty, Resource("AccentButtonBorderBrush")));
        AddPresenterState(ThemeStyleClasses.Primary, ":pointerover", "AccentButtonBackgroundPointerOver", "AccentButtonForegroundPointerOver", "AccentButtonBorderBrushPointerOver");
        AddPresenterState(ThemeStyleClasses.Primary, ":pressed", "AccentButtonBackgroundPressed", "AccentButtonForegroundPressed", "AccentButtonBorderBrushPressed");
        AddPresenterState(ThemeStyleClasses.Primary, ":disabled", "AccentButtonBackgroundDisabled", "AccentButtonForegroundDisabled", "AccentButtonBorderBrushDisabled");

        // subtle: no fill or border at rest; hover and press show the state fills.
        Add(
            x => x.OfType<Button>().Class(ThemeStyleClasses.Subtle),
            (TemplatedControl.BackgroundProperty, Brushes.Transparent),
            (TemplatedControl.BorderBrushProperty, Brushes.Transparent));
        AddPresenterState(ThemeStyleClasses.Subtle, ":pointerover", AvaloniaThemeGenerator.BrushPrefix + "color.state.hover", "ButtonForegroundPointerOver", null);
        AddPresenterState(ThemeStyleClasses.Subtle, ":pressed", AvaloniaThemeGenerator.BrushPrefix + "color.state.pressed", "ButtonForegroundPressed", null);
        Add(
            x => x.OfType<Button>().Class(ThemeStyleClasses.Subtle).Class(":disabled").Template().OfType<ContentPresenter>().Name(_contentPresenter),
            (ContentPresenter.BackgroundProperty, Brushes.Transparent),
            (ContentPresenter.BorderBrushProperty, Brushes.Transparent));

        // danger: the quiet button with danger text, kept under hover and press.
        Add(x => x.OfType<Button>().Class(ThemeStyleClasses.Danger), (TemplatedControl.ForegroundProperty, TokenBrush("color.text.danger")));
        foreach (var state in IsPhone ? new[] { ":pressed" } : [":pointerover", ":pressed"])
        {
            Add(
                x => x.OfType<Button>().Class(ThemeStyleClasses.Danger).Class(state).Template().OfType<ContentPresenter>().Name(_contentPresenter),
                (ContentPresenter.ForegroundProperty, TokenBrush("color.text.danger")));
        }
    }

    private void AddPresenterState(string styleClass, string state, string background, string foreground, string? border)
    {
        // A phone has no hover (doc 93 "Desktop and phone split").
        if (IsPhone && state == ":pointerover")
        {
            return;
        }

        var style = Add(
            x => x.OfType<Button>().Class(styleClass).Class(state).Template().OfType<ContentPresenter>().Name(_contentPresenter),
            (ContentPresenter.BackgroundProperty, Resource(background)),
            (ContentPresenter.ForegroundProperty, Resource(foreground)));
        if (border is not null)
        {
            style.Setters.Add(new Setter(ContentPresenter.BorderBrushProperty, Resource(border)));
        }
    }

    // Fluent already sizes fields and combo boxes to the 32 px row (TextControlThemeMinHeight, ComboBoxMinHeight); only the border
    // eases.
    private void AddFields() =>
        AddTransitions(x => x.OfType<TextBox>().Template().OfType<Border>().Name("PART_BorderElement"), Border.BorderBrushProperty, Border.BackgroundProperty);

    private void AddLists()
    {
        // Lists draw on whatever surface holds them; the rows carry the state.
        Add(
            x => x.OfType<ListBox>(),
            (TemplatedControl.BackgroundProperty, Brushes.Transparent),
            (TemplatedControl.BorderThicknessProperty, new Thickness(0)));
        Add(
            x => x.OfType<ListBoxItem>(),
            (TemplatedControl.PaddingProperty, new Thickness(N("space.md") - 3, N("space.sm"), N("space.md"), N("space.sm"))));

        // A 3 px accent bar on the selected row, drawn as the left border so the row never shifts when selection moves. The Fluent
        // template binds its presenter's border to the item's, so the item properties carry it.
        Add(
            x => x.OfType<ListBoxItem>(),
            (TemplatedControl.BorderThicknessProperty, new Thickness(3, 0, 0, 0)),
            (TemplatedControl.BorderBrushProperty, Brushes.Transparent));
        Add(
            x => x.OfType<ListBoxItem>().Class(":selected"),
            (TemplatedControl.BorderBrushProperty, TokenBrush("color.accent.default")));
        AddTransitions(x => x.OfType<ListBoxItem>().Template().OfType<ContentPresenter>().Name(_contentPresenter), ContentPresenter.BackgroundProperty);
    }

    private void AddTabs()
    {
        Add(
            x => x.OfType<TabItem>(),
            (Layoutable.MinHeightProperty, N("layout.tabstrip.height")),
            (TemplatedControl.PaddingProperty, new Thickness(N("space.md"), 0)),
            (TemplatedControl.FontSizeProperty, N("font.size.body")));
        AddTransitions(x => x.OfType<TabItem>(), TemplatedControl.ForegroundProperty);
    }

    private void AddOverlays()
    {
        Add(
            x => x.OfType<Separator>(),
            (TemplatedControl.BackgroundProperty, TokenBrush("color.border.subtle")),
            (Layoutable.HeightProperty, 1.0),
            (Layoutable.MinHeightProperty, 1.0),
            (Layoutable.MarginProperty, new Thickness(0, N("space.xs"))));

        // Tool tips open on hover, so a phone has none to style.
        if (IsPhone)
        {
            return;
        }

        Add(
            x => x.OfType<ToolTip>(),
            (TemplatedControl.CornerRadiusProperty, new CornerRadius(N("radius.sm"))),
            (TemplatedControl.PaddingProperty, new Thickness(N("space.sm"), N("space.xs") + 2)),
            (TemplatedControl.FontSizeProperty, N("font.size.label")));
    }

    // Keyboard focus (:focus-visible, never a pointer click) draws one ring in color.focus.ring, focus.ring.width wide, inside the
    // control: the hairline border takes the ring colour and an inset box shadow makes up the rest of the width. Inside, because
    // nothing then clips it and the layout never shifts. These controls drop the Fluent focus adorner so the ring is never doubled.
    private void AddFocusRings()
    {
        var ringColour = TokenColour.Parse(_tokens["color.focus.ring"]).ToColor();
        var ring = new ImmutableSolidColorBrush(ringColour);
        var width = N("focus.ring.width");
        var buttonRing = new BoxShadows(new BoxShadow { Spread = Math.Max(0, width - 1), Color = ringColour, IsInset = true });
        var rowRing = new BoxShadows(new BoxShadow { Spread = width, Color = ringColour, IsInset = true });

        // An empty adorner, not null: a null template falls back to the adorner layer's default.
        var noAdorner = new FuncTemplate<Control>(() => new Panel());
        Add(x => x.OfType<Button>(), (Control.FocusAdornerProperty, noAdorner));
        Add(x => x.OfType<ListBoxItem>(), (Control.FocusAdornerProperty, noAdorner));
        // The presenter's border is template-bound to the button's, so the ring colour goes on the button itself.
        Add(x => x.OfType<Button>().Class(":focus-visible"), (TemplatedControl.BorderBrushProperty, ring));
        // Fluent's hover and press states set the presenter's border directly, so the ring is repeated there to survive them.
        Add(
            x => x.OfType<Button>().Class(":focus-visible").Template().OfType<ContentPresenter>().Name(_contentPresenter),
            (ContentPresenter.BorderBrushProperty, ring));
        Add(
            x => x.OfType<Button>().Class(":focus-visible").Template().OfType<ContentPresenter>().Name(_contentPresenter),
            (ContentPresenter.BoxShadowProperty, buttonRing));
        Add(
            x => x.OfType<ListBoxItem>().Class(":focus-visible").Template().OfType<ContentPresenter>().Name(_contentPresenter),
            (ContentPresenter.BoxShadowProperty, rowRing));
    }

    /// <summary>A setter value that builds a fresh <see cref="Transitions"/> for each control the style applies to.</summary>
    private sealed class TransitionsTemplate(Func<Transitions> build) : ITemplate
    {
        public object? Build() => build();
    }
}
