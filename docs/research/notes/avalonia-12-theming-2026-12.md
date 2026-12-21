# Avalonia 12 theming (research notes, 2026-12-12)

Status: RESEARCHED. Gathered for doc 101 (UI revamp). Some vendor docs hosts were unreachable from the research session; claims are tagged as verified from source, secondary (search excerpt) or UNVERIFIED.


## Session constraints found
- docs.avaloniaui.net, avaloniaui.net, newreleases.io, wieslawsoltes.github.io: DNS failure from this session. Docs claims below come from search snippets only (secondary) or are UNVERIFIED.
- github.com and raw.githubusercontent.com (main branch) readable. Bash not available to this agent.

## Verified from primary source (GitHub main branch, read this session)
Q1 Fluent keys
- src/Avalonia.Themes.Fluent/Accents/BaseResources.xaml: SystemControlBackground*/Foreground*/Highlight*/Disabled* brushes. Brushes that reference SystemAccentColor use DynamicResource; the neutral ones use StaticResource. ControlCornerRadius=3, OverlayCornerRadius=5, ControlContentThemeFontSize=14, ContentControlThemeFontFamily="fonts:Inter#Inter, $Default". Light and HighContrast dictionaries define no keys. Dark differs only in opacity of some HighlightListAccent/AltListAccent brushes and SystemControlTransientBorderBrush (0.36 vs 0.14).
- src/Avalonia.Themes.Fluent/Accents/BaseColorsPalette.xaml: 29 colour keys (SystemAltHighColor, SystemBaseHighColor, SystemChromeMediumLowColor, SystemRegionColor, etc.) in ThemeVariant dictionaries keyed "Default" and "Dark" (file labels them Default and Dark; light palette inferred).
- src/Avalonia.Themes.Fluent/Controls/Button.xaml: ButtonBackground/Foreground/BorderBrush, ButtonBorderThemeThickness, ControlCornerRadius, ButtonPadding, *PointerOver, *Pressed, *Disabled, Accent* variants. Uses ^:pointerover, ^:pressed, ^:disabled, ^.accent.
- src/Avalonia.Themes.Fluent/Controls/TextBox.xaml: TextControlBackground/Foreground/BorderBrush, *Focused, *PointerOver, *Disabled, TextControlSelectionHighlightColor, TextControlPlaceholderForeground, TextControlBorderThemeThicknessFocused, TextControlButton*. Pseudo-classes: :pointerover, :pressed, :disabled, :checked, :indeterminate, :touch-mode, :focus, :error, :empty.
- Controls/ListBoxItem.xaml: ListBoxItemPadding; SystemControlHighlightListLowBrush, SystemControlHighlightListMediumBrush, SystemControlHighlightListAccent{Low,Medium,High}Brush, SystemControlHighlightAltBaseHighBrush, SystemControlDisabledBaseMediumLowBrush. Pseudo-classes: :selected, :pointerover, :pressed, :disabled, :not(:focus).
- Q5 focus-visible: `:focus-visible` does NOT appear in Controls/TextBox.xaml or Controls/ListBoxItem.xaml (both read). Only `:focus` and `:not(:focus)` are used.
- Q4 density: src/Avalonia.Themes.Fluent/DensityStyles/ contains only Compact.xaml.
- Q4 palettes: src/Avalonia.Themes.Fluent/ColorPaletteResources.cs: `public partial class ColorPaletteResources : ResourceProvider`, remarks "can only be used in FluentTheme.Palettes". Accent-derived keys (AccentKey, AccentDark1-3, AccentLight1-3) recalculate on AccentProperty change and call RaiseResourcesChanged. Other colours are stored in _colors.
- Q2 ThemeVariant: src/Avalonia.Base/Styling/ThemeVariant.cs: static Default, Light, Dark; `public sealed record ThemeVariant`; public ctor `ThemeVariant(object key, ThemeVariant? inheritVariant)`; throws if inheritVariant is Default; equality by Key only. Custom variants are supported in code.
- Q2 ControlTheme: src/Avalonia.Base/Styling/ControlTheme.cs: `public class ControlTheme : StyleBase`; ctors `()` and `(Type targetType)`; props TargetType, BasedOn. Setters/Template not in the excerpt (UNVERIFIED whether inherited from StyleBase).
- Q4 breaking (GitHub wiki, 0.10 to 11.0 section): FluentTheme/SimpleTheme `Mode` property removed, use RequestedThemeVariant; Fluent and Simple no longer in the main Avalonia package (own PackageReference). No 12.0 section in the wiki page.

## Verified from GitHub release pages (summarised by fetch tool, verify wording)
Q4 12.0.0: Themeable Client Window Decorations (#20770); forced CSD (#20976); SystemDecorations renamed WindowDecorations (#20796); GroupBox (#19366); PlaceholderForeground on TextBox/AutoCompleteBox/CalendarDatePicker/NumericUpDown (#20303); TabItem.Icon type change plus IconTemplate (#20939); FontCollection customization (#19756); TextOptions (#20107); HeadlessWindow.SetRenderScaling (#20888); headless HarfBuzz default (#20561); IResourceHost2 merged into IResourceHost (#20576); binding plugins and DataAnnotations validation disabled by default (#20623); obsolete members removed (#20617).
Q4 12.1.0: ThemeVariant Default resets to system on Android (#16340); RequestedThemeVariant default value fix (#21624); Win32Properties.WindowCornerPreference (#21615); ColorView transparent checkerboard (#21613); region dirty-rect clipping disabled by default (#21553); stencil buffers enabled by default (#21586); text fallback itemisation rework (#21631).

## Secondary (search snippets, docs unreachable)
- Q4: 12.0 breaking list (per search summary of docs page): .NET 8+ only; Avalonia.Diagnostics removed; SkiaSharp 3.0; Tizen, Direct2D1, Avalonia.Browser.Blazor, BinaryFormatter removed. Avalonia.Themes.Fluent 12.2.1 on NuGet.
- Q4 palettes: Accent is bindable and changes at runtime; other palette props read once at startup. FluentTheme palettes: Light and Dark only (search summary; conflicts with source naming "Default"; UNVERIFIED for 12).
- Q4 density: DensityStyle Normal/Compact (11.x doc snippets; source confirms Compact.xaml exists).
- Q6 fonts: FontManagerOptions has DefaultFamilyName, FontFamilyMappings, FontFallbacks; URI form avares://Assembly/Path#Family; font files must be AvaloniaResource. WithInterFont(): not found (UNVERIFIED; likely not an API).
- Q9 headless: [AvaloniaFact]/[AvaloniaTheory] attributes; window.Show(); window.CaptureRenderedFrame() returns WriteableBitmap; Avalonia.Headless.XUnit includes Avalonia.Themes.Fluent (search snippets; docs not fetched).
- Q8 transparency: TransparencyLevelHint takes a list; first supported wins (Mica, AcrylicBlur, Blur, Transparent). Mica is Windows 11; AcrylicBlur Windows 10 1803+; macOS Transparent only. ExperimentalAcrylicBorder: no evidence found (UNVERIFIED).

## Not yet verified (gaps)
- Q1 exact list of ~60 keys by control with values (only partly read; Expander, ScrollBar, ToolTip, ContextMenu, CheckBox, ComboBox, Separator keys in Controls/*.xaml and FluentControlResources.xaml not fully read; the 12.x files may differ).
- Q2 docs for ControlTheme in C#, ThemeVariantScope, DynamicResource-from-code APIs (GetResourceObservable): no docs fetched; source not read.
- Q3 GetResourceObservable / ToBinding source not read.
- Q5 BoxShadow, CornerRadius, BrushTransition, BoxShadowsTransition, DoubleTransition: source not read.
- Q7 PathIcon/StreamGeometry guidance: nothing read.
- Q9 Headless source file HeadlessWindowExtensions.cs path returned 404 (path wrong); CaptureRenderedFrame not confirmed from source.
