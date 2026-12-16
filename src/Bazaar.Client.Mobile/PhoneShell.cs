using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.BackStack.Abstractions;
using Bazaar.Client.Gestures;
using Bazaar.Client.Gestures.Avalonia;
using Bazaar.Client.Materials;
using Bazaar.Client.Motion;
using Bazaar.Client.Motion.Avalonia;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.PhoneCoach;
using Bazaar.Client.PhoneCoach.Avalonia;
using Bazaar.Client.Posture;
using Bazaar.Client.Settings;

namespace Bazaar.Client.Mobile;

/// <summary>
/// The phone's root view. Folded shows a single-column pager, one pane per page; unfolded shows two panes side
/// by side per page (doc 29). The pane list comes from the <see cref="PaneRegistry"/> in registration order.
/// Pane bodies are placeholders that name the pane until the GC and Kanban panes plug in.
/// </summary>
public sealed class PhoneShell : UserControl, IDisposable, IPagerNavigator
{
    private readonly PaneRegistry _registry;
    private readonly Func<string, Control?>? _paneBody;
    private readonly Carousel _pager = new();
    private readonly SpringTranslateAnimator _settle;
    private IReadOnlyList<IReadOnlyList<string>> _pages = [];
    private IReadOnlyList<string>? _profileKinds;
    private readonly IScreenHistory? _history;
    private readonly ScreenStackPresenter? _presenter;
    private readonly ChatNameStrip _strip;
    private readonly PeekEdges _peek;
    private readonly Func<IReadOnlyList<string>, string> _pageTitle;
    private string? _chatTitle;

    /// <param name="registry">The panes to page through, in order.</param>
    /// <param name="paneBody">Returns the real view for a pane kind, or null to show the kind-name placeholder.</param>
    /// <param name="gestures">The swipe and hold thresholds. Null uses the doc 93 defaults.</param>
    /// <param name="haptics">Plays the haptic ticks for radial sectors and swipe commits. Null plays none.</param>
    /// <param name="radialSectors">The radial menu's sectors, in order. Null uses the doc 29 default seven.</param>
    /// <param name="motion">The motion level and tokens; null uses the phone defaults. At the reduced level swipes settle without animation.</param>
    /// <param name="frames">Animation frames for the spring settle; null uses the pager's top level.</param>
    /// <param name="history">The back stack. With one, screens pushed on it show over the pager and system back pops them with the predictive transition (doc 93). Null keeps the shell a plain pager.</param>
    /// <param name="screenView">Returns the view for a pushed stack entry, or null for a placeholder. Used only with <paramref name="history"/>.</param>
    /// <param name="backSource">The system back gesture. Null wires no system back; <see cref="GoBack"/> still pops.</param>
    /// <param name="backSettings">Predictive back thresholds; null uses the doc 93 defaults.</param>
    /// <param name="settings">The client settings. With them the shell shows the first-run coach once and records it as seen (<see cref="CoachSettingKeys.Seen"/>, registered through <see cref="CoachController.Definitions"/>). Null shows no coach.</param>
    /// <param name="pageTitle">The name the top strip shows for a page, from its pane kinds. Null names the chat page by <see cref="ChatTitle"/> and every other page by its pane's name (<see cref="PhonePageTitles"/>).</param>
    /// <param name="coachOptions">Strip, peek and coach sizes; null uses the defaults.</param>
    /// <param name="coachSteps">The coach prompts, for localised text; null uses the English defaults.</param>
    public PhoneShell(PaneRegistry registry, Func<string, Control?>? paneBody = null, GestureOptions? gestures = null, IReadOnlyList<string>? radialSectors = null, IHaptics? haptics = null, MotionSettings? motion = null, IFrameDriver? frames = null, IScreenHistory? history = null, Func<ScreenEntry, Control?>? screenView = null, IBackGestureSource? backSource = null, GestureSettings? backSettings = null, IClientSettings? settings = null, Func<IReadOnlyList<string>, string>? pageTitle = null, PhoneCoachOptions? coachOptions = null, IReadOnlyList<CoachStep>? coachSteps = null)
    {
        ArgumentNullException.ThrowIfNull(registry);
        _registry = registry;
        _paneBody = paneBody;
        // Every view in the shell is phone UI: shared views such as the chat take their phone profile from this (doc 101 section 6.1).
        ThemeVisuals.SetIsPhone(this, true);

        // The phone screen title: the heading family at the phone title size (doc 101 sections 2 and 6.1).
        var title = ThemeVisuals.PhoneTitle("Bazaar");
        MobileTheme.Length(title, "space.lg", space => title.Margin = new Thickness(space, space, space, space / 2));
        DockPanel.SetDock(title, Dock.Top);

        // The gesture layer wraps the pager and is the last child, so DockPanel gives it the remaining height.
        Gestures = new PhoneGestureLayer(_pager, radialSectors, gestures, haptics);
        // The page follows the finger, then settles with the Fluid spring from the release velocity (doc 93, package 4).
        var frameDriver = frames ?? new TopLevelFrameDriver(_pager);
        var motionSettings = motion ?? new MotionSettings(MotionPlatform.Phone);
        _settle = new SpringTranslateAnimator(_pager, frameDriver, motionSettings);
        Gestures.SwipeProgressed += (_, dx) => _settle.Follow(dx);
        Gestures.SwipeCancelled += (_, _) => _settle.Cancel();
        Gestures.SwipeCommitted += (_, direction) =>
        {
            var next = direction == SwipeDirection.Next;
            if (next ? GoToNext() : GoToPrevious())
            {
                // The new page enters from where the old one left.
                _settle.Commit(_pager.Bounds.Width, next ? 1 : -1);
            }
            else
            {
                _settle.Cancel();
            }
        };
        Gestures.DictationChanged += (_, on) => DictationChanged?.Invoke(this, on);
        Gestures.RadialReleased += (_, release) => RadialReleased?.Invoke(this, release);
        _pageTitle = pageTitle ?? (kinds => PhonePageTitles.For(kinds, _chatTitle));
        var options = coachOptions ?? PhoneCoachOptions.Default;
        // The strip names the chats and the peek edges show the neighbours, so a swipe is visible before the finger moves (doc 93).
        _strip = new ChatNameStrip(options);
        _strip.Selected += (_, index) => GoToPage(index);
        DockPanel.SetDock(_strip, Dock.Top);
        _peek = new PeekEdges(options);
        var body = new Grid { Children = { Gestures, _peek } };
        var main = new DockPanel { Children = { title, _strip, body } };
        var root = new Grid { Children = { main } };
        if (settings is not null)
        {
            Coach = new CoachController(settings, coachSteps);
            root.Children.Add(new CoachOverlay(Coach, motionSettings, frameDriver, options));
        }

        Content = root;
        _pager.SelectionChanged += (_, _) => RefreshStrip();
        BuildPages();

        if (history is not null)
        {
            _history = history;
            _presenter = new ScreenStackPresenter(body, Gestures, history, screenView ?? (_ => null), backSource, frameDriver, motionSettings, backSettings);
            history.Changed += (_, _) =>
            {
                // A pushed screen covers the pager, so the pager's strip and peek edges go with it.
                _strip.IsVisible = !history.CanPop;
                _peek.IsVisible = !history.CanPop;
                CanGoBackChanged?.Invoke(this, history.CanPop);
            };
        }
    }

    /// <summary>The first-run coach state, or null when the shell was built without client settings. The settings screen calls <see cref="CoachController.Replay"/> on it.</summary>
    public CoachController? Coach { get; }

    /// <summary>The top chat-name strip.</summary>
    public ChatNameStrip Strip => _strip;

    /// <summary>
    /// The open chat's title (the GC display name), which the strip shows for the chat page (doc 100 section 5); null while the head
    /// has not learned it, and the page reads "Chats". Setting it renames the page at once. Ignored when the head passed its own
    /// page names.
    /// </summary>
    public string? ChatTitle
    {
        get => _chatTitle;
        set
        {
            if (string.Equals(_chatTitle, value, StringComparison.Ordinal))
            {
                return;
            }

            _chatTitle = value;
            RefreshStrip();
        }
    }

    /// <summary>The peek edges over the pager.</summary>
    public PeekEdges Peek => _peek;

    /// <summary>
    /// The pager's custom accessibility actions (Next chat, Previous chat, Open menu), current for the page on screen. The head maps them to TalkBack
    /// custom actions and refreshes them on <see cref="AccessibilityActionsChanged"/>; each calls the same code a gesture does.
    /// </summary>
    public IReadOnlyList<PagerAction> AccessibilityActions => PagerAccessibility.Build(this);

    /// <summary>Raised after the page or the page list changes, so the head can refresh the enabled actions.</summary>
    public event EventHandler? AccessibilityActionsChanged;

    /// <summary>The "Open menu" action was used (or a head asked for the menu without a hold). The head shows the radial sectors as a standard action list.</summary>
    public event EventHandler? MenuRequested;

    /// <inheritdoc />
    int IPagerNavigator.PageCount => _pages.Count;

    /// <inheritdoc />
    public bool OpenMenu()
    {
        if (MenuRequested is not { } handler)
        {
            return false;
        }

        handler(this, EventArgs.Empty);
        return true;
    }

    /// <summary>The swipe and hold layer over the pager. Heads and tests reach the radial overlay through it.</summary>
    public PhoneGestureLayer Gestures { get; }

    /// <summary>Dictation should start (true) or stop (false) as the finger moves in the radial menu.</summary>
    public event EventHandler<bool>? DictationChanged;

    /// <summary>The radial menu was released: a sector to open, a transcript to place in the composer, or a cancel.</summary>
    public event EventHandler<RadialRelease>? RadialReleased;

    /// <summary>The back stack, or null when the shell was built without one.</summary>
    public IScreenHistory? History => _history;

    /// <summary>The predictive back host over the top two screens, or null at the root (or without a stack).</summary>
    public PredictiveBackHost? BackHost => _presenter?.BackHost;

    /// <summary>The view on top: the pager at the root, otherwise the pushed screen's view.</summary>
    public Control CurrentScreenView => _presenter?.CurrentView ?? Gestures;

    /// <summary>True when back would pop a screen. The head enables its system back callback only while this is true, so back at the root leaves the app.</summary>
    public bool CanGoBack => _history?.CanPop ?? false;

    /// <summary>Raised with the new <see cref="CanGoBack"/> after the stack changes.</summary>
    public event EventHandler<bool>? CanGoBackChanged;

    /// <summary>Pops the top screen at once (no transition). Returns false at the root. Also the route for the accessibility back action.</summary>
    public bool GoBack() => _history?.Pop() ?? false;

    public LayoutVariant Layout { get; private set; } = LayoutVariant.Folded;

    /// <summary>
    /// Revision of the server profile on screen, or null while the shell shows the registry order (no profile applied yet).
    /// </summary>
    public long? ProfileRevision { get; private set; }

    /// <summary>The pages currently shown, each a list of pane kinds in order.</summary>
    public IReadOnlyList<IReadOnlyList<string>> Pages => _pages;

    /// <summary>Index of the page on screen, or -1 when there are no pages.</summary>
    public int SelectedPage => _pages.Count == 0 ? -1 : _pager.SelectedIndex;

    /// <summary>Shows the page that holds the pane of <paramref name="paneKind"/>. Returns false when no page holds it.</summary>
    public bool ShowPane(string paneKind)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(paneKind);
        var index = _pages.ToList().FindIndex(page => page.Contains(paneKind, StringComparer.Ordinal));
        if (index < 0)
        {
            return false;
        }

        GoToPage(index);
        return true;
    }

    /// <summary>Shows the next page. Returns false on the last page. Also the route for the accessibility action "Next chat".</summary>
    public bool GoToNext() => Step(+1);

    /// <summary>Shows the previous page. Returns false on the first page. Also the route for the accessibility action "Previous chat".</summary>
    public bool GoToPrevious() => Step(-1);

    /// <summary>Stops listening to the back stack and the system back gesture.</summary>
    public void Dispose() => _presenter?.Dispose();

    /// <summary>
    /// Applies the material policy to the phone's translucent chrome (doc 93 Materials; doc 101 section 6.1): the strip follows the
    /// strip decision, the radial the overlay decision and sheets the sheet decision, so reduce-transparency, battery saver, a missed
    /// frame budget or <c>client.materials = opaque</c> turn them opaque. The head calls it once the shell is built and again whenever
    /// the materials environment may have changed (the settings binder applied a change, or the app resumed).
    /// </summary>
    public void ApplyMaterials(IMaterialPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        PhoneMaterial.SetOpaque(this, policy.Resolve(MaterialSurface.Sheet).IsOpaque);
        PhoneMaterial.SetOpaque(_strip, policy.Resolve(MaterialSurface.Strip).IsOpaque);
        PhoneMaterial.SetOpaque(Gestures.Radial, policy.Resolve(MaterialSurface.Overlay).IsOpaque);
    }

    private bool Step(int delta)
    {
        var target = _pager.SelectedIndex + delta;
        if (_pages.Count == 0 || target < 0 || target >= _pages.Count)
        {
            return false;
        }

        _pager.SelectedIndex = target;
        return true;
    }

    /// <summary>Shows a page by index. Out-of-range indexes are ignored.</summary>
    public void GoToPage(int index)
    {
        if (index >= 0 && index < _pages.Count)
        {
            _pager.SelectedIndex = index;
        }
    }

    /// <summary>
    /// Shows the cached profile, if one is stored, so a cold start paints before the network answers (doc 29, doc 27).
    /// A missing or corrupt cache leaves the registry order on screen.
    /// </summary>
    /// <returns>True when a cached profile was shown.</returns>
    public bool ShowCachedProfile(IProfileCache cache)
    {
        ArgumentNullException.ThrowIfNull(cache);
        var cached = cache.Load();
        if (cached is null)
        {
            return false;
        }

        ApplyProfile(cached.Profile);
        return true;
    }

    /// <summary>
    /// Replaces the pages with a server profile. A fresh profile replaces the cached one. The first visible pane stays
    /// on screen when the new profile still has a pane at that position.
    /// </summary>
    public void ApplyProfile(PhoneProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var firstPane = FirstVisiblePane();
        _profileKinds = profile.PaneKinds.ToArray();
        ProfileRevision = profile.Revision;
        BuildPages();
        SelectPageContaining(firstPane);
    }

    /// <summary>Switches variants locally when the posture or width changes. No round trip (doc 29).</summary>
    public LayoutVariant ApplyPosture(PostureState posture, HalfOpenLayoutPolicy halfOpen, double widthDp)
    {
        SetLayout(PostureLayout.Select(posture, halfOpen, widthDp));
        return Layout;
    }

    private void SetLayout(LayoutVariant variant)
    {
        if (variant == Layout)
        {
            return;
        }

        // Keep the first visible pane in view across the switch, so a fold does not jump the user to another pane.
        var firstPane = FirstVisiblePane();
        Layout = variant;
        BuildPages();
        SelectPageContaining(firstPane);
    }

    /// <summary>Index into the pane list of the first pane on the selected page.</summary>
    private int FirstVisiblePane() => Math.Max(_pager.SelectedIndex, 0) * PanePages.PanesPerPage(Layout);

    /// <summary>Selects the page that holds the pane at <paramref name="paneIndex"/>, or the last page if it is past the end.</summary>
    private void SelectPageContaining(int paneIndex) =>
        _pager.SelectedIndex = Math.Min(paneIndex / PanePages.PanesPerPage(Layout), Math.Max(_pages.Count - 1, 0));

    private void BuildPages()
    {
        // The applied profile's pane order wins; the registry order is what shows before any profile.
        _pages = PanePages.Paginate(Layout, _profileKinds ?? _registry.Kinds);
        _pager.Items.Clear();

        if (_pages.Count == 0)
        {
            _pager.Items.Add(MobileTheme.Placeholder("No panes yet"));
            RefreshStrip();
            return;
        }

        foreach (var page in _pages)
        {
            _pager.Items.Add(PageView(page));
        }

        _pager.SelectedIndex = 0;
        RefreshStrip();
    }

    private void RefreshStrip()
    {
        var state = ChatStrip.From(_pages.Select(_pageTitle).ToList(), SelectedPage);
        _strip.Update(state);
        _peek.Update(state);
        AccessibilityActionsChanged?.Invoke(this, EventArgs.Empty);
    }

    private Grid PageView(IReadOnlyList<string> kinds)
    {
        // One star column per pane: a folded page gives its one pane the full width, an unfolded page splits it in two.
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(string.Join(",", kinds.Select(_ => "*"))) };
        MobileTheme.Length(grid, "space.sm", space => grid.Margin = new Thickness(space));
        for (var i = 0; i < kinds.Count; i++)
        {
            Control body = _paneBody?.Invoke(kinds[i]) ?? MobileTheme.Placeholder(kinds[i]);
            var placeholder = new Border { BorderThickness = new Thickness(1), Child = body };
            MobileTheme.Brush(placeholder, Border.BackgroundProperty, "color.surface.raised");
            MobileTheme.Brush(placeholder, Border.BorderBrushProperty, "color.border.default");
            MobileTheme.Length(placeholder, "radius.md", radius => placeholder.CornerRadius = new CornerRadius(radius));
            MobileTheme.Length(placeholder, "space.sm", space => placeholder.Margin = new Thickness(space));
            MobileTheme.Length(placeholder, "space.md", space => placeholder.Padding = new Thickness(space));
            Grid.SetColumn(placeholder, i);
            grid.Children.Add(placeholder);
        }

        return grid;
    }
}
