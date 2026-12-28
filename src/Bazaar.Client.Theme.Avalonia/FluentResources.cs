using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Bazaar.Client.Fonts;

namespace Bazaar.Client.Theme.Avalonia;

/// <summary>
/// Maps the resolved Bazaar tokens onto the resource keys the stock Fluent control themes read (Avalonia.Themes.Fluent 12.2.1:
/// Accents/BaseResources.xaml and the per-control resources), so every stock control takes the Bazaar look without per-view work.
/// The keys go into the same dictionary as the tokens, which sits in <c>Application.Resources</c> and therefore wins over the Fluent
/// theme dictionaries, and a theme switch replaces them together. Every key was checked against the strings in the 12.2.1 assembly.
/// </summary>
internal sealed class FluentResources
{
    private static readonly IBrush _transparent = new ImmutableSolidColorBrush(Colors.Transparent);

    private readonly ResourceDictionary _target;
    private readonly IReadOnlyDictionary<string, string> _tokens;

    private FluentResources(ResourceDictionary target, IReadOnlyDictionary<string, string> tokens)
    {
        _target = target;
        _tokens = tokens;
    }

    /// <summary>Adds the Fluent keys for <paramref name="tokens"/> (resolved, fallbacks filled) to <paramref name="target"/>.</summary>
    public static void AddTo(ResourceDictionary target, IReadOnlyDictionary<string, string> tokens, bool dark) =>
        new FluentResources(target, tokens).Add(dark);

    private TokenColour T(string token) => TokenColour.Parse(_tokens[token]);

    private double N(string token) => double.Parse(_tokens[token], NumberStyles.Float, CultureInfo.InvariantCulture);

    private void Brush(string key, TokenColour colour) => _target[key] = new SolidColorBrush(colour.ToColor());

    private void Brushes(TokenColour colour, params string[] keys)
    {
        foreach (var key in keys)
        {
            Brush(key, colour);
        }
    }

    private void Clear(params string[] keys)
    {
        foreach (var key in keys)
        {
            _target[key] = _transparent;
        }
    }

    private void ColourKey(string key, TokenColour colour) => _target[key] = colour.ToColor();

    private void Add(bool dark)
    {
        var baseBackground = T("color.background.base");
        var surface = T("color.background.surface");
        var sunken = T("color.surface.sunken");
        var raised = T("color.surface.raised");
        var overlay = T("color.surface.overlay");
        var text = T("color.text.primary");
        var secondary = T("color.text.secondary");
        var muted = T("color.text.muted");
        var disabled = T("color.text.disabled");
        var linkText = T("color.text.accent");
        var danger = T("color.text.danger");
        var onAccent = T("color.text.on.accent");
        var border = T("color.border.default");
        var subtle = T("color.border.subtle");
        var strong = T("color.border.strong");
        var accent = T("color.accent.default");
        var accentHover = T("color.accent.hover");
        var accentPressed = T("color.accent.pressed");
        var hover = T("color.state.hover");
        var pressed = T("color.state.pressed");
        var selected = T("color.state.selected");
        var ring = T("color.focus.ring");

        // A control raised on a surface lifts a little further under the pointer and settles back when pressed.
        var raisedHover = raised.Mix(text, dark ? 0.06 : 0.04);
        var raisedPressed = raised.Mix(baseBackground, 0.35);
        var selectedHover = selected.Mix(text, 0.04);
        var selectedPressed = selected.Mix(text, 0.08);
        var accentDisabled = accent.Mix(surface, 0.6);
        // Inputs read as wells: recessed on dark themes, white-raised on light ones.
        var field = dark ? sunken : raised;

        // Accent ramp and the system palette the remaining Fluent brushes are built from.
        ColourKey("SystemAccentColor", accent);
        ColourKey("SystemAccentColorLight1", accentHover);
        ColourKey("SystemAccentColorLight2", accentHover.Mix(text, 0.15));
        ColourKey("SystemAccentColorLight3", accentHover.Mix(text, 0.3));
        ColourKey("SystemAccentColorDark1", accentPressed);
        ColourKey("SystemAccentColorDark2", accentPressed.Mix(baseBackground, 0.2));
        ColourKey("SystemAccentColorDark3", accentPressed.Mix(baseBackground, 0.4));
        ColourKey("SystemRegionColor", baseBackground);
        ColourKey("SystemErrorTextColor", danger);
        ColourKey("SystemListLowColor", hover);
        ColourKey("SystemListMediumColor", pressed);

        // Window, page and text.
        Brushes(baseBackground, "SystemRegionBrush", "SystemControlBackgroundAltHighBrush", "SystemControlPageBackgroundAltHighBrush");
        Brushes(surface, "SystemControlBackgroundChromeMediumLowBrush", "SystemControlPageBackgroundChromeLowBrush", "SystemControlBackgroundAltMediumHighBrush");
        Brushes(raised, "SystemControlBackgroundChromeMediumBrush", "SystemControlBackgroundListLowBrush");
        Brushes(text, "SystemControlForegroundBaseHighBrush", "SystemControlHighlightAltBaseHighBrush", "SystemControlPageTextBaseHighBrush", "SystemControlHighlightAltBaseMediumHighBrush", "SystemControlForegroundChromeWhiteBrush");
        Brushes(secondary, "SystemControlForegroundBaseMediumHighBrush", "SystemControlForegroundBaseMediumBrush", "SystemControlPageTextBaseMediumBrush", "SystemControlDescriptionTextForegroundBrush", "SystemControlHighlightAltBaseMediumBrush");
        Brushes(strong, "SystemControlForegroundBaseMediumLowBrush", "SystemControlBackgroundBaseMediumLowBrush");
        Brushes(border, "SystemControlForegroundBaseLowBrush", "SystemControlBackgroundBaseLowBrush", "SystemControlHighlightBaseLowBrush");
        Brushes(disabled, "SystemControlDisabledBaseMediumLowBrush", "SystemControlDisabledChromeDisabledLowBrush", "SystemControlForegroundChromeDisabledLowBrush");
        Brushes(subtle, "SystemControlDisabledBaseLowBrush", "SystemControlDisabledChromeDisabledHighBrush");
        Brushes(linkText, "SystemControlForegroundAccentBrush", "SystemControlHyperlinkTextBrush", "SystemControlHyperlinkBaseHighBrush");
        Brushes(accent, "SystemControlBackgroundAccentBrush", "SystemControlHighlightAccentBrush", "SystemControlHighlightAltAccentBrush");
        Brush("SystemControlDisabledAccentBrush", accentDisabled);
        Brush("SystemControlErrorTextForegroundBrush", danger);
        Brushes(overlay, "SystemControlTransientBackgroundBrush", "FlyoutPresenterBackground");
        Brushes(border, "SystemControlTransientBorderBrush");

        // List rows (ListBoxItem, ListViewItem): neutral hover, neutral selected fill; the accent bar comes from the styles.
        Brushes(hover, "SystemControlHighlightListLowBrush");
        Brushes(pressed, "SystemControlHighlightListMediumBrush");
        Brushes(selected, "SystemControlHighlightListAccentLowBrush", "SystemControlHighlightAltListAccentLowBrush");
        Brushes(selectedHover, "SystemControlHighlightListAccentMediumBrush", "SystemControlHighlightAltListAccentMediumBrush");
        Brushes(selectedPressed, "SystemControlHighlightListAccentHighBrush", "SystemControlHighlightAltListAccentHighBrush");

        // Keyboard focus visual (FocusAdorner): one accent ring, no Fluent double ring.
        Brush("SystemControlFocusVisualPrimaryBrush", ring);
        Clear("SystemControlFocusVisualSecondaryBrush");
        _target["SystemControlFocusVisualPrimaryThickness"] = new Thickness(N("focus.ring.width"));
        _target["SystemControlFocusVisualSecondaryThickness"] = new Thickness(0);
        _target["SystemControlFocusVisualMargin"] = new Thickness(-N("focus.ring.offset"));

        // Shape and type.
        _target["ControlCornerRadius"] = new CornerRadius(N("radius.sm"));
        _target["OverlayCornerRadius"] = new CornerRadius(N("radius.md"));
        _target["ContentControlThemeFontFamily"] = BazaarFonts.Resolve(_tokens["font.family.ui"]);
        _target["ControlContentThemeFontSize"] = N("font.size.body");

        // Buttons: quiet by default (raised fill, hairline border); the Fluent "accent" class and the Bazaar "primary" class fill
        // with the accent.
        Brush("ButtonBackground", raised);
        Brush("ButtonBackgroundPointerOver", raisedHover);
        Brush("ButtonBackgroundPressed", raisedPressed);
        Brush("ButtonBackgroundDisabled", surface);
        Brushes(text, "ButtonForeground", "ButtonForegroundPointerOver", "ButtonForegroundPressed");
        Brush("ButtonForegroundDisabled", disabled);
        Brush("ButtonBorderBrush", border);
        Brush("ButtonBorderBrushPointerOver", strong);
        Brush("ButtonBorderBrushPressed", border);
        Brush("ButtonBorderBrushDisabled", subtle);
        Brush("AccentButtonBackground", accent);
        Brush("AccentButtonBackgroundPointerOver", accentHover);
        Brush("AccentButtonBackgroundPressed", accentPressed);
        Brush("AccentButtonBackgroundDisabled", accentDisabled);
        Brushes(onAccent, "AccentButtonForeground", "AccentButtonForegroundPointerOver", "AccentButtonForegroundPressed");
        Brush("AccentButtonForegroundDisabled", onAccent.Mix(accentDisabled, 0.4));
        Brush("AccentButtonBorderBrush", accent);
        Brush("AccentButtonBorderBrushPointerOver", accentHover);
        Brush("AccentButtonBorderBrushPressed", accentPressed);
        Brush("AccentButtonBorderBrushDisabled", accentDisabled);
        Brush("SplitButtonBackground", raised);
        Brush("SplitButtonBackgroundPointerOver", raisedHover);
        Brush("SplitButtonBackgroundPressed", raisedPressed);
        Brush("SplitButtonBackgroundDisabled", surface);
        Brushes(text, "SplitButtonForeground", "SplitButtonForegroundPointerOver", "SplitButtonForegroundPressed");
        Brush("SplitButtonForegroundDisabled", disabled);
        Brush("SplitButtonBorderBrush", border);
        Brush("SplitButtonBorderBrushPointerOver", strong);
        Brush("SplitButtonBorderBrushPressed", border);
        Brush("SplitButtonBorderBrushDisabled", subtle);
        Clear("HyperlinkButtonBackground", "HyperlinkButtonBackgroundPointerOver", "HyperlinkButtonBackgroundPressed", "HyperlinkButtonBackgroundDisabled");
        Brushes(linkText, "HyperlinkButtonForeground", "HyperlinkButtonForegroundPointerOver", "HyperlinkButtonForegroundPressed");
        Brush("HyperlinkButtonForegroundDisabled", disabled);

        // Text fields.
        Brushes(field, "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused");
        Brush("TextControlBackgroundDisabled", surface);
        Brush("TextControlBorderBrush", strong);
        Brush("TextControlBorderBrushPointerOver", strong.Mix(secondary, 0.35));
        Brush("TextControlBorderBrushFocused", ring);
        Brush("TextControlBorderBrushDisabled", subtle);
        _target["TextControlBorderThemeThickness"] = new Thickness(1);
        _target["TextControlBorderThemeThicknessFocused"] = new Thickness(1);
        Brushes(text, "TextControlForeground", "TextControlForegroundPointerOver", "TextControlForegroundFocused");
        Brush("TextControlForegroundDisabled", disabled);
        Brushes(muted, "TextControlPlaceholderForeground", "TextControlPlaceholderForegroundPointerOver", "TextControlPlaceholderForegroundFocused");
        Brush("TextControlPlaceholderForegroundDisabled", disabled);
        Brush("TextControlSelectionHighlightColor", accent.WithAlpha(0.35));
        Clear("TextControlButtonBackground", "TextControlButtonBorderBrush", "TextControlButtonBorderBrushPointerOver", "TextControlButtonBorderBrushPressed");
        Brush("TextControlButtonBackgroundPointerOver", hover);
        Brush("TextControlButtonBackgroundPressed", pressed);
        Brush("TextControlButtonForeground", secondary);
        Brushes(text, "TextControlButtonForegroundPointerOver", "TextControlButtonForegroundPressed");

        // Combo boxes: a quiet button that opens an overlay list.
        Brush("ComboBoxBackground", raised);
        Brush("ComboBoxBackgroundPointerOver", raisedHover);
        Brush("ComboBoxBackgroundPressed", raisedPressed);
        Brush("ComboBoxBackgroundDisabled", surface);
        Brush("ComboBoxBackgroundUnfocused", raised);
        Brush("ComboBoxBackgroundBorderBrushFocused", ring);
        Brush("ComboBoxBackgroundBorderBrushUnfocused", border);
        Brush("ComboBoxBorderBrush", border);
        Brush("ComboBoxBorderBrushPointerOver", strong);
        Brush("ComboBoxBorderBrushPressed", border);
        Brush("ComboBoxBorderBrushDisabled", subtle);
        Brushes(text, "ComboBoxForeground", "ComboBoxForegroundFocused", "ComboBoxForegroundFocusedPressed");
        Brush("ComboBoxForegroundDisabled", disabled);
        Brushes(muted, "ComboBoxPlaceHolderForeground", "ComboBoxPlaceHolderForegroundFocusedPressed");
        Brushes(secondary, "ComboBoxDropDownGlyphForeground", "ComboBoxDropDownGlyphForegroundFocused", "ComboBoxDropDownGlyphForegroundFocusedPressed");
        Brush("ComboBoxDropDownGlyphForegroundDisabled", disabled);
        Brush("ComboBoxDropDownBackground", overlay);
        Brush("ComboBoxDropDownBorderBrush", border);
        Clear("ComboBoxItemBackground", "ComboBoxItemBackgroundDisabled", "ComboBoxItemBorderBrushDisabled", "ComboBoxItemBorderBrushPointerOver", "ComboBoxItemBorderBrushPressed", "ComboBoxItemBorderBrushSelected", "ComboBoxItemBorderBrushSelectedDisabled", "ComboBoxItemBorderBrushSelectedPointerOver", "ComboBoxItemBorderBrushSelectedPressed");
        Brush("ComboBoxItemBackgroundPointerOver", hover);
        Brush("ComboBoxItemBackgroundPressed", pressed);
        Brushes(selected, "ComboBoxItemBackgroundSelected", "ComboBoxItemBackgroundSelectedDisabled");
        Brush("ComboBoxItemBackgroundSelectedPointerOver", selectedHover);
        Brush("ComboBoxItemBackgroundSelectedPressed", selectedPressed);
        Brushes(text, "ComboBoxItemForeground", "ComboBoxItemForegroundPointerOver", "ComboBoxItemForegroundPressed", "ComboBoxItemForegroundSelected", "ComboBoxItemForegroundSelectedPointerOver", "ComboBoxItemForegroundSelectedPressed");
        Brushes(disabled, "ComboBoxItemForegroundDisabled", "ComboBoxItemForegroundSelectedDisabled");

        // Check boxes and radio buttons: hairline well when off, accent fill when on.
        foreach (var state in new[] { "Unchecked", "Checked", "Indeterminate" })
        {
            Brushes(text, "CheckBoxForeground" + state, "CheckBoxForeground" + state + "PointerOver", "CheckBoxForeground" + state + "Pressed");
            Brush("CheckBoxForeground" + state + "Disabled", disabled);
            Clear("CheckBoxBackground" + state, "CheckBoxBackground" + state + "PointerOver", "CheckBoxBackground" + state + "Pressed", "CheckBoxBackground" + state + "Disabled");
            Clear("CheckBoxBorderBrush" + state, "CheckBoxBorderBrush" + state + "PointerOver", "CheckBoxBorderBrush" + state + "Pressed", "CheckBoxBorderBrush" + state + "Disabled");
        }

        Brush("CheckBoxCheckBackgroundFillUnchecked", field);
        Brush("CheckBoxCheckBackgroundFillUncheckedPointerOver", hover);
        Brush("CheckBoxCheckBackgroundFillUncheckedPressed", pressed);
        Brush("CheckBoxCheckBackgroundFillUncheckedDisabled", surface);
        Brush("CheckBoxCheckBackgroundStrokeUnchecked", strong);
        Brush("CheckBoxCheckBackgroundStrokeUncheckedPointerOver", strong.Mix(secondary, 0.35));
        Brush("CheckBoxCheckBackgroundStrokeUncheckedPressed", secondary);
        Brush("CheckBoxCheckBackgroundStrokeUncheckedDisabled", subtle);
        Clear("CheckBoxCheckGlyphForegroundUnchecked", "CheckBoxCheckGlyphForegroundUncheckedPointerOver", "CheckBoxCheckGlyphForegroundUncheckedPressed", "CheckBoxCheckGlyphForegroundUncheckedDisabled");
        foreach (var state in new[] { "Checked", "Indeterminate" })
        {
            Brush("CheckBoxCheckBackgroundFill" + state, accent);
            Brush("CheckBoxCheckBackgroundFill" + state + "PointerOver", accentHover);
            Brush("CheckBoxCheckBackgroundFill" + state + "Pressed", accentPressed);
            Brush("CheckBoxCheckBackgroundFill" + state + "Disabled", accentDisabled);
            Brushes(onAccent, "CheckBoxCheckGlyphForeground" + state, "CheckBoxCheckGlyphForeground" + state + "PointerOver", "CheckBoxCheckGlyphForeground" + state + "Pressed");
            Brush("CheckBoxCheckGlyphForeground" + state + "Disabled", onAccent.Mix(accentDisabled, 0.4));
            Brush("CheckBoxCheckBackgroundStroke" + state + "PointerOver", accentHover);
            Brush("CheckBoxCheckBackgroundStroke" + state + "Pressed", accentPressed);
            Brush("CheckBoxCheckBackgroundStroke" + state + "Disabled", accentDisabled);
        }

        Brush("CheckBoxCheckBackgroundStrokeIndeterminate", accent);
        Brushes(text, "RadioButtonForeground", "RadioButtonForegroundPointerOver", "RadioButtonForegroundPressed");
        Brush("RadioButtonForegroundDisabled", disabled);
        Clear("RadioButtonBackground", "RadioButtonBackgroundPointerOver", "RadioButtonBackgroundPressed", "RadioButtonBackgroundDisabled", "RadioButtonBorderBrush", "RadioButtonBorderBrushPointerOver", "RadioButtonBorderBrushPressed", "RadioButtonBorderBrushDisabled");
        Brush("RadioButtonOuterEllipseFill", field);
        Brush("RadioButtonOuterEllipseFillPointerOver", hover);
        Brush("RadioButtonOuterEllipseFillPressed", pressed);
        Brush("RadioButtonOuterEllipseFillDisabled", surface);
        Brush("RadioButtonOuterEllipseStroke", strong);
        Brush("RadioButtonOuterEllipseStrokePointerOver", strong.Mix(secondary, 0.35));
        Brush("RadioButtonOuterEllipseStrokePressed", secondary);
        Brush("RadioButtonOuterEllipseStrokeDisabled", subtle);
        Brush("RadioButtonOuterEllipseCheckedFill", accent);
        Brush("RadioButtonOuterEllipseCheckedFillPointerOver", accentHover);
        Brush("RadioButtonOuterEllipseCheckedFillPressed", accentPressed);
        Brush("RadioButtonOuterEllipseCheckedFillDisabled", accentDisabled);
        Brush("RadioButtonOuterEllipseCheckedStroke", accent);
        Brush("RadioButtonOuterEllipseCheckedStrokePointerOver", accentHover);
        Brush("RadioButtonOuterEllipseCheckedStrokePressed", accentPressed);
        Brush("RadioButtonOuterEllipseCheckedStrokeDisabled", accentDisabled);
        Brushes(onAccent, "RadioButtonCheckGlyphFill", "RadioButtonCheckGlyphFillPointerOver", "RadioButtonCheckGlyphFillPressed");
        Brush("RadioButtonCheckGlyphFillDisabled", onAccent.Mix(accentDisabled, 0.4));
        Clear("RadioButtonCheckGlyphStroke", "RadioButtonCheckGlyphStrokePointerOver", "RadioButtonCheckGlyphStrokePressed", "RadioButtonCheckGlyphStrokeDisabled");

        // Toggle switches: on fill is the accent, off is a hairline well.
        Brushes(text, "ToggleSwitchContentForeground");
        Brush("ToggleSwitchHeaderForegroundDisabled", disabled);
        Clear("ToggleSwitchContainerBackground", "ToggleSwitchContainerBackgroundPointerOver", "ToggleSwitchContainerBackgroundPressed");
        Brush("ToggleSwitchFillOff", field);
        Brush("ToggleSwitchFillOffPointerOver", hover);
        Brush("ToggleSwitchFillOffPressed", pressed);
        Brush("ToggleSwitchFillOffDisabled", surface);
        Brush("ToggleSwitchStrokeOff", strong);
        Brush("ToggleSwitchStrokeOffPointerOver", strong.Mix(secondary, 0.35));
        Brush("ToggleSwitchStrokeOffPressed", secondary);
        Brush("ToggleSwitchStrokeOffDisabled", subtle);
        Brush("ToggleSwitchKnobFillOff", secondary);
        Brush("ToggleSwitchKnobFillOffPointerOver", text);
        Brush("ToggleSwitchKnobFillOffPressed", text);
        Brush("ToggleSwitchKnobFillOffDisabled", disabled);
        Brush("ToggleSwitchFillOn", accent);
        Brush("ToggleSwitchFillOnPointerOver", accentHover);
        Brush("ToggleSwitchFillOnPressed", accentPressed);
        Brush("ToggleSwitchFillOnDisabled", accentDisabled);
        Brush("ToggleSwitchStrokeOn", accent);
        Brush("ToggleSwitchStrokeOnPointerOver", accentHover);
        Brush("ToggleSwitchStrokeOnPressed", accentPressed);
        Brush("ToggleSwitchStrokeOnDisabled", accentDisabled);
        Brushes(onAccent, "ToggleSwitchKnobFillOn", "ToggleSwitchKnobFillOnPointerOver", "ToggleSwitchKnobFillOnPressed");
        Brush("ToggleSwitchKnobFillOnDisabled", onAccent.Mix(accentDisabled, 0.4));

        // Sliders.
        Brushes(accent, "SliderTrackValueFill", "SliderThumbBackground");
        Brushes(accentHover, "SliderTrackValueFillPointerOver", "SliderThumbBackgroundPointerOver");
        Brushes(accentPressed, "SliderTrackValueFillPressed", "SliderThumbBackgroundPressed");
        Brushes(accentDisabled, "SliderTrackValueFillDisabled", "SliderThumbBackgroundDisabled");
        Brushes(border, "SliderTrackFill", "SliderTrackFillPressed", "SliderTickBarFill");
        Brush("SliderTrackFillPointerOver", strong);
        Brushes(subtle, "SliderTrackFillDisabled", "SliderTickBarFillDisabled");
        Clear("SliderContainerBackground", "SliderContainerBackgroundPointerOver", "SliderContainerBackgroundPressed", "SliderContainerBackgroundDisabled");

        // Tabs: quiet headers, the selected one in primary text over an accent underline.
        Clear("TabItemHeaderBackgroundUnselected", "TabItemHeaderBackgroundUnselectedPointerOver", "TabItemHeaderBackgroundUnselectedPressed", "TabItemHeaderBackgroundSelected", "TabItemHeaderBackgroundSelectedPointerOver", "TabItemHeaderBackgroundSelectedPressed", "TabItemHeaderBackgroundDisabled");
        Brush("TabItemHeaderForegroundUnselected", secondary);
        Brushes(text, "TabItemHeaderForegroundUnselectedPointerOver", "TabItemHeaderForegroundUnselectedPressed", "TabItemHeaderForegroundSelected", "TabItemHeaderForegroundSelectedPointerOver", "TabItemHeaderForegroundSelectedPressed");
        Brush("TabItemHeaderForegroundDisabled", disabled);
        Brush("TabItemHeaderSelectedPipeFill", accent);
        _target["TabItemHeaderFontSize"] = N("font.size.body");
        _target["TabItemHeaderThemeFontWeight"] = FontWeight.Medium;
        _target["TabItemMinHeight"] = N("layout.tabstrip.height");
        _target["TabItemHeaderMargin"] = new Thickness(N("space.md"), 0);

        // Scroll bars: a thin thumb that only widens under the pointer, on a clear track, no arrow chrome.
        Clear("ScrollBarBackground", "ScrollBarBorderBrush", "ScrollBarTrackFill", "ScrollBarTrackStroke", "ScrollBarTrackStrokePointerOver", "ScrollBarButtonBackground", "ScrollBarButtonBackgroundPointerOver", "ScrollBarButtonBackgroundPressed", "ScrollBarButtonBackgroundDisabled", "ScrollBarButtonBorderBrush", "ScrollBarButtonBorderBrushPointerOver", "ScrollBarButtonBorderBrushPressed", "ScrollBarButtonBorderBrushDisabled");
        Brush("ScrollBarBackgroundPointerOver", surface.Mix(text, 0.03).WithAlpha(0.6));
        Brush("ScrollBarTrackFillPointerOver", surface.Mix(text, 0.03).WithAlpha(0.6));
        ColourKey("ScrollBarThumbBackgroundColor", muted.WithAlpha(0.45));
        ColourKey("ScrollBarPanningThumbBackgroundColor", muted.WithAlpha(0.35));
        Brush("ScrollBarPanningThumbBackground", muted.WithAlpha(0.35));
        Brush("ScrollBarThumbFillPointerOver", secondary.WithAlpha(0.7));
        Brush("ScrollBarThumbFillPressed", text.WithAlpha(0.7));
        Brush("ScrollBarThumbFillDisabled", disabled.WithAlpha(0.3));
        Brushes(muted, "ScrollBarButtonArrowForeground", "ScrollBarForeground");
        Brushes(text, "ScrollBarButtonArrowForegroundPointerOver", "ScrollBarButtonArrowForegroundPressed");
        Brush("ScrollBarButtonArrowForegroundDisabled", disabled);
        _target["ScrollBarSize"] = 10.0;

        // Tool tips, menus and flyouts sit on the overlay surface with a hairline border.
        Brush("ToolTipBackground", overlay);
        Brush("ToolTipForeground", text);
        Brush("ToolTipBorderBrush", border);
        _target["ToolTipContentThemeFontSize"] = N("font.size.label");
        _target["ToolTipBorderThemeThickness"] = new Thickness(1);
        Brush("MenuFlyoutPresenterBackground", overlay);
        Brush("MenuFlyoutPresenterBorderBrush", border);
        Clear("MenuFlyoutItemBackground", "MenuFlyoutItemBackgroundDisabled");
        Brush("MenuFlyoutItemBackgroundPointerOver", hover);
        Brush("MenuFlyoutItemBackgroundPressed", pressed);
        Brushes(text, "MenuFlyoutItemForeground", "MenuFlyoutItemForegroundPointerOver", "MenuFlyoutItemForegroundPressed");
        Brush("MenuFlyoutItemForegroundDisabled", disabled);
        Brushes(muted, "MenuFlyoutItemKeyboardAcceleratorTextForeground", "MenuFlyoutItemKeyboardAcceleratorTextForegroundPointerOver", "MenuFlyoutItemKeyboardAcceleratorTextForegroundPressed");
        Brush("MenuFlyoutItemKeyboardAcceleratorTextForegroundDisabled", disabled);
        Brushes(secondary, "MenuFlyoutSubItemChevron", "MenuFlyoutSubItemChevronPointerOver", "MenuFlyoutSubItemChevronPressed", "MenuFlyoutSubItemChevronSubMenuOpened");
        Brush("MenuFlyoutSubItemChevronDisabled", disabled);

        // Expanders follow the surface rules. Fluent 12 declares most expander keys as colours (the disabled ones as brushes); each keeps its stock type.
        ColourKey("ExpanderHeaderBackground", surface);
        ColourKey("ExpanderHeaderBackgroundPointerOver", hover);
        ColourKey("ExpanderHeaderBackgroundPressed", pressed);
        ColourKey("ExpanderHeaderBackgroundDisabled", surface);
        ColourKey("ExpanderHeaderBorderBrush", border);
        ColourKey("ExpanderHeaderBorderBrushPressed", border);
        ColourKey("ExpanderContentBorderBrush", border);
        ColourKey("ExpanderHeaderBorderBrushPointerOver", strong);
        Brush("ExpanderHeaderBorderBrushDisabled", subtle);
        ColourKey("ExpanderHeaderForeground", text);
        ColourKey("ExpanderHeaderForegroundPointerOver", text);
        ColourKey("ExpanderHeaderForegroundPressed", text);
        Brush("ExpanderHeaderForegroundDisabled", disabled);
        ColourKey("ExpanderContentBackground", surface);
        ColourKey("ExpanderChevronForeground", secondary);
        ColourKey("ExpanderChevronForegroundPointerOver", text);
        ColourKey("ExpanderChevronForegroundPressed", text);
        Brush("ExpanderChevronForegroundDisabled", disabled);

        // Tree rows follow the list-row rules.
        Clear("TreeViewItemBackground", "TreeViewItemBackgroundDisabled", "TreeViewItemBorderBrush", "TreeViewItemBorderBrushDisabled", "TreeViewItemBorderBrushPointerOver", "TreeViewItemBorderBrushPressed", "TreeViewItemBorderBrushSelected", "TreeViewItemBorderBrushSelectedDisabled", "TreeViewItemBorderBrushSelectedPointerOver", "TreeViewItemBorderBrushSelectedPressed");
        Brush("TreeViewItemBackgroundPointerOver", hover);
        Brush("TreeViewItemBackgroundPressed", pressed);
        Brushes(selected, "TreeViewItemBackgroundSelected", "TreeViewItemBackgroundSelectedDisabled");
        Brush("TreeViewItemBackgroundSelectedPointerOver", selectedHover);
        Brush("TreeViewItemBackgroundSelectedPressed", selectedPressed);
        Brushes(text, "TreeViewItemForeground", "TreeViewItemForegroundPointerOver", "TreeViewItemForegroundPressed", "TreeViewItemForegroundSelected", "TreeViewItemForegroundSelectedPointerOver", "TreeViewItemForegroundSelectedPressed");
        Brushes(disabled, "TreeViewItemForegroundDisabled", "TreeViewItemForegroundSelectedDisabled");
    }
}
