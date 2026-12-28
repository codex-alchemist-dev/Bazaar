using Avalonia.Controls;
using Bazaar.Accessibility;
using Bazaar.Client.DesktopChrome;
using Bazaar.Client.Materials;
using Bazaar.Client.Motion.Avalonia;
using Bazaar.Client.Posture;
using Bazaar.Client.Theme;
using Bazaar.Localisation;

namespace Bazaar.Client.Shell;

/// <summary>
/// The one call a desktop head makes for the visual system (doc 93): materials on the window chrome and the posture layout in the
/// window. Call <see cref="Install"/> before <see cref="ShellHost.Install"/>, which then wraps the result in the accessibility chrome.
/// The head supplies the platform pieces (its <see cref="IMaterialEnvironmentSource"/> and <see cref="IPostureSource"/>); nothing here
/// reads the OS.
/// </summary>
public sealed class ShellVisuals : IDisposable
{
    private readonly MotionSettings _motion;
    private DesktopChromeShell? _chrome;
    private IShellAnnouncer? _announcer;

    private ShellVisuals(ShellMaterials materials, ShellPosture posture, MotionSettings motion)
    {
        Materials = materials;
        Posture = posture;
        _motion = motion;
    }

    /// <summary>The desktop chrome (sidebar, top strip, sheet host) once <see cref="MountDesktopChrome"/> has run; otherwise null.</summary>
    public DesktopChromeShell? Chrome => _chrome;

    /// <summary>Chrome materials: wrap sidebars, the top strip and sheets with <see cref="ShellMaterials.Surface"/>.</summary>
    public ShellMaterials Materials { get; }

    /// <summary>The posture layout: put the current pane in <see cref="ShellPosture.PaneSlot"/>.</summary>
    public ShellPosture Posture { get; }

    /// <summary>
    /// Sets the window's content to the posture layout holding <paramref name="chat"/> (and <paramref name="pane"/> where there is one)
    /// and applies the chrome material to the window. <paramref name="variants"/> says which posture layouts have a pane region; a head that
    /// shows one thing full width passes <c>LayoutVariants.None</c>. The chat and pane are never wrapped in a material: they are content.
    /// </summary>
    public static ShellVisuals Install(
        Window window,
        Control? chat,
        Control? pane,
        IMaterialEnvironmentSource environment,
        IPostureSource posture,
        ThemeDefinition theme,
        MotionSettings motion,
        IFrameDriver? frames = null,
        Func<Bazaar.Client.Posture.LayoutVariants>? variants = null)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(environment);

        window.Content = null;
        var materials = new ShellMaterials(new MaterialPolicy(environment), theme, environment as IMaterialFeedback);
        var shellPosture = ShellPosture.Mount(chat, pane, posture, motion, frames, variants);
        window.Content = shellPosture.Panel;
        materials.AttachWindow(window);
        return new ShellVisuals(materials, shellPosture, motion);
    }

    /// <summary>
    /// The desktop shell layout (doc 100 section 2): sets the window's content to <paramref name="columns"/> (the rail, the chat, the
    /// pane area and the status bar) and applies the chrome material to the window. The columns sit in the posture layout's first slot
    /// with no pane variant, so they always fill the window; the posture still tracks a fold for a head that has one. The rail follows
    /// the chrome decision (<see cref="ShellColumns.RailShowsBackdrop"/>): the window's material shows through it where the policy
    /// allows translucency (doc 93: "Mica or acrylic on window and rail"), and it is opaque otherwise; the chat and panes stay opaque.
    /// With a <paramref name="firstRun"/> screen the slot holds <see cref="FirstRunGate"/>: the screen over the hidden columns until
    /// first run completes, then the columns, and <paramref name="shown"/> runs (doc 101 section 6).
    /// </summary>
    public static ShellVisuals InstallColumns(
        Window window,
        ShellColumns columns,
        IMaterialEnvironmentSource environment,
        IPostureSource posture,
        ThemeDefinition theme,
        MotionSettings motion,
        IFrameDriver? frames = null,
        FirstRunScreen? firstRun = null,
        Action? shown = null)
    {
        ArgumentNullException.ThrowIfNull(columns);

        Control body = firstRun is null ? columns : FirstRunGate.Compose(firstRun, columns, shown);
        ShellVisuals visuals = Install(window, body, null, environment, posture, theme, motion, frames, () => Bazaar.Client.Posture.LayoutVariants.None);
        visuals.Columns = columns;
        visuals.Materials.Follow(MaterialSurface.Chrome, decision => columns.RailShowsBackdrop = !decision.IsOpaque);
        return visuals;
    }

    /// <summary>The three-column layout once <see cref="InstallColumns"/> has run; otherwise null.</summary>
    public ShellColumns? Columns { get; private set; }

    /// <summary>
    /// Desktop heads only: puts the sidebar, top strip and sheet host around the posture layout (doc 93, Desktop and phone split). The
    /// window's content becomes the chrome and the posture panel moves into its content slot, so chat and pane stay unwrapped. The
    /// chrome surfaces are drawn through <see cref="Materials"/>, so they follow the OS and the person's setting like the window does.
    /// Call it once, before <see cref="ShellHost.Install"/>. Pass the head's <paramref name="locale"/> (and any translated
    /// <paramref name="catalogues"/>) and the chrome's names follow it, English being the fallback; <paramref name="labels"/> is
    /// used only when no locale is passed.
    /// </summary>
    public DesktopChromeShell MountDesktopChrome(
        Window window,
        ThemeDefinition theme,
        IFrameDriver? frames = null,
        ChromeLabels? labels = null,
        ILocaleSource? locale = null,
        IEnumerable<MessageCatalog>? catalogues = null)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(theme);
        if (_chrome is not null)
        {
            throw new InvalidOperationException("The desktop chrome is already mounted.");
        }

        Control? content = window.Content as Control;
        window.Content = null;
        var placeholder = new Border();
        DesktopChromeShell chrome = DesktopChromeShell.Create(Materials.Surface, theme, _motion, frames ?? new TopLevelFrameDriver(placeholder), content, labels);
        _chrome = chrome;
        if (locale is not null)
        {
            // The chrome's names and announcements follow the active locale and change with it, with no restart.
            chrome.Follow(new ChromeLabelSource(locale, catalogues));
        }

        chrome.Sheets.Announcer = _announcer is null ? null : new SheetAnnouncer(_announcer);
        window.Content = chrome.View;
        return chrome;
    }

    /// <summary>
    /// Sends sheet open and close announcements through the window's live region (the announcer <see cref="ShellHost.Install"/> returns).
    /// Works before or after <see cref="MountDesktopChrome"/>.
    /// </summary>
    public void AnnounceThrough(IShellAnnouncer announcer)
    {
        ArgumentNullException.ThrowIfNull(announcer);
        _announcer = announcer;
        _chrome?.Sheets.Announcer = new SheetAnnouncer(announcer);
    }

    /// <summary>Switches the window material, the chrome and (through them) every surface to another theme.</summary>
    public void ApplyTheme(ThemeDefinition theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        Materials.Theme = theme;
        _chrome?.Theme.Use(theme);
    }

    public void Dispose()
    {
        Posture.Dispose();
        Columns?.Dispose();
    }

    private sealed class SheetAnnouncer(IShellAnnouncer inner) : ISheetAnnouncer
    {
        public void Announce(string text) => inner.Announce(AnnouncementCategory.Dialog, text);
    }
}
