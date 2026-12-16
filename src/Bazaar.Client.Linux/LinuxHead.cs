using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Bazaar.Accessibility;
using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Abstractions.Server;
using Bazaar.Client.Abstractions.Wire;
using Bazaar.Client.Athanor;
using Bazaar.Client.Athanor.Hosting;
using Bazaar.Client.Athanor.Pane;
using Bazaar.Client.Calcinato.Session;
using Bazaar.Client.Chat;
using Bazaar.Client.Chat.Abstractions;
using Bazaar.Client.Chat.Avalonia;
using Bazaar.Client.ColdArchive;
using Bazaar.Client.CompanyGrowth.Avalonia;
using Bazaar.Client.Constellation;
using Bazaar.Client.Constellation.Abstractions;
using Bazaar.Client.Core;
using Bazaar.Client.Core.Panes;
using Bazaar.Client.DefaultApp;
using Bazaar.Client.DefaultApp.Linux;
using Bazaar.Client.Focus;
using Bazaar.Client.Gc;
using Bazaar.Client.GitSolarSystem.Abstractions;
using Bazaar.Client.GitSolarSystem.Http;
using Bazaar.Client.Hive;
using Bazaar.Client.LayoutHost;
using Bazaar.Client.Linux.Approvals;
using Bazaar.Client.Linux.Constellation;
using Bazaar.Client.Linux.Updates;
using Bazaar.Client.Modules;
using Bazaar.Client.Motion;
using Bazaar.Client.Motion.Avalonia;
using Bazaar.Client.Navigation;
using Bazaar.Client.Navigation.Abstractions;
using Bazaar.Client.PaneFeeds;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Client.Posture;
using Bazaar.Client.Preferences;
using Bazaar.Client.Preferences.Abstractions;
using Bazaar.Client.Presence;
using Bazaar.Client.Presence.Abstractions;
using Bazaar.Client.RyuseiFuda;
using Bazaar.Client.Settings;
using Bazaar.Client.SharedWire;
using Bazaar.Client.Shell;
using Bazaar.Client.MemoryInbox.Avalonia;
using Bazaar.Client.Skills.Avalonia;
using Bazaar.Client.Souls;
using Bazaar.Client.Terminal.Wire;
using Bazaar.Client.Theme;
using Bazaar.Client.Views;
using Bazaar.Contracts.Modules;
using Bazaar.Contracts.Panes;
using Bazaar.Ex;
using Bazaar.Ex.Head;
using Bazaar.Localisation;
using Bazaar.SupportBundle;

namespace Bazaar.Client.Linux;

/// <summary>What <see cref="LinuxHead"/> needs from the process around it.</summary>
/// <param name="Settings">The dev chat settings from the environment (doc 30 section 1). Null means no chat is configured.</param>
/// <param name="Paths">Where this head keeps its per-user state.</param>
/// <param name="Args">The command line.</param>
/// <param name="Updates">The update host whose <c>update.check</c> command the palette runs.</param>
/// <param name="DataDir">The client data directory the support bundle reads and writes.</param>
/// <param name="ClientBuild">Build label sent in the chat <c>hello</c>.</param>
/// <param name="Log">Receives one line per problem.</param>
/// <param name="ProjectId">The project the Kanban board and Schedule pane show, chosen before the window opens (doc 93 section 8). Null when none is chosen.</param>
internal sealed record LinuxHeadOptions(
    ChatConnectionSettings? Settings,
    LinuxPaths Paths,
    IReadOnlyList<string> Args,
    UpdateHost Updates,
    string DataDir,
    string ClientBuild,
    Action<string> Log,
    Guid? ProjectId = null);

/// <summary>
/// The Linux head's pane host (doc 30 section 1, doc 28): composes the pane modules into a registry, shows one pane at a time in
/// the main window, and gives the palette its commands. Navigation, the command runner and the preference store share the
/// <see cref="ViewActionRouter"/> the modules' view documents act through (doc 41c section 6). The dev chat settings from the
/// environment still start a chat, which the GC pane then shows.
/// </summary>
internal sealed class LinuxHead : IAsyncDisposable
{

    private const string _athanorFlag = "--athanor";

    private readonly ContentControl _slot = new() { HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch, VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Stretch };
    private Control? _layoutView;
    private ShellVisuals? _visuals;
    public StatusBarModel StatusBar { get; } = new();
    public RegionMap Regions { get; } = new();
    private readonly CommandRunner _commands = new();
    private readonly LatePaneSurface _surface = new();
    private readonly TerminalSessionManager _terminals;
    private readonly ServerTerminalConnection? _terminalWire;
    private readonly GcChatSwitch _gcChats;
    private readonly GcListViewModel _gcList;
    private readonly LinuxHeadOptions _options;
    private readonly UpdateNoticeBanner _banner;
    private readonly UpdateRestart _restart;
    private readonly AthanorEditorServices? _athanor;
    private readonly EditorThemeSync? _themeSync;
    private readonly AthanorPaneModule? _athanorModule;
    private readonly SharedWireClient _sharedWire;
    private readonly ConnectionChipFeed _connectionFeed;
    private readonly Bazaar.Client.Services.ClientServiceComposition _clientServices;
    private readonly PresenceReceiver _presence;
    private PaneModelFeeds _feeds = new();
    private readonly PaneRefresh _paneRefresh = new();
    private int _disposed;

    private LinuxHead(LinuxHeadOptions options)
    {
        _options = options;
        var log = options.Log;

        // Panes and the Constellation tiles come from the company server this build was made for (doc 37 section 4a).
        try
        {
            Bazaar.Client.ServerAddress.ServerAddressStartup.Connect(Bazaar.SupportBundle.ClientDataPaths.DataDir(Environment.GetEnvironmentVariable), Environment.GetEnvironmentVariable);
        }
        catch (InvalidOperationException ex)
        {
            log($"Bazaar: {ex.Message}");
        }

        // The dev environment (BAZAAR_TOKEN) is a signed-in token for the panes too, so the pane routes and the chat agree on who is connected.
        if (options.Settings is { Token: { Length: > 0 } devToken } && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(ChatConnectionSettings.TokenVariable)))
        {
            ClientCredential.Use(() => devToken);
        }

        // The saved session was loaded by Program.Main before the window (LinuxClientSessions.StartCredential), so the pane feeds carry it.
        // Panes the server describes open with the model it sends (Org, Calendar, Interrupts, Analytics, the start dashboard), never with an empty one.
        _feeds = ServerPaneFeeds.Create(ClientServer.Current, "linux", options.ProjectId);

        Directory.CreateDirectory(options.Paths.StateDirectory);
        // The panes' one socket for requests (Hive grants). Its token comes from ServerEndpoint.Credential, the signed-in session's.
        _sharedWire = SharedWireClient.Create(ClientServer.Current, new FileCursorStore(Path.Combine(options.Paths.StateDirectory, "panes-cursors.json")), "panes-" + Environment.MachineName.ToLowerInvariant(), "linux", options.ClientBuild);
        // Agent presence rides the panes' socket (docs/design/23): the Presence pane and the head's other presence views read it.
        _presence = PresenceWiring.Attach(_sharedWire.Client);
        // Doc 101 section 6: the first-run screen is kept aside, not put in the window, so the window builds its shell as usual; the gate
        // shows the screen over the hidden shell until first run completes, and a pane opened meanwhile lands behind it. The panes' socket
        // waits for it: a hello sent before sign-in is refused for good, and the shell would stay offline.
        FirstRun = FirstRunScreens.TryBuild(options.Args);
        if (FirstRun is null)
        {
            _sharedWire.Start();
        }
        else
        {
            FirstRun.Then(_sharedWire.Start);
        }
        // The connection chip (doc 100 section 2, doc 27) follows the panes' socket with the rules the Windows head uses: update required,
        // live, a short grace read as connecting, then offline with the age of what it last received.
        _connectionFeed = FollowConnection(_sharedWire.Client, StatusBar);
        // Client modules with no pane (offline sync) start in the background once this device is signed in (docs/design/56 section 9, PROPOSED).
        _clientServices = Bazaar.Client.Services.ClientServiceComposition.Create(
            Bazaar.Distribution.DistributionManifest.ReadEmbedded(typeof(LinuxModules).Assembly, LinuxModules.ManifestResource),
            ClientServer.Current,
            LinuxClientSessions.Store,
            options.Paths.StateDirectory,
            log);
        _ = _clientServices.RunAsync();
        // Server terminals attach over their own wire connection, made only when a server is configured and started on the first attach.
        _terminalWire = options.Settings is { } server
            ? ServerTerminalConnection.Create(new TerminalWireEndpoint(server.Server, server.Token, "linux", options.ClientBuild))
            : null;
        _terminals = CalcinatoTerminalPanes.CreateSessions(_terminalWire?.Hub);
        // --athanor shows the editor pane (doc 57 section 2.2). The editor is composed only then, so a normal start pays nothing for it.
        var showAthanor = options.Args.Contains(_athanorFlag, StringComparer.Ordinal);
        _athanorModule = showAthanor ? new AthanorPaneModule() : null;
        var modules = _athanorModule is null ? LinuxModules.Create() : [.. LinuxModules.Create(), _athanorModule];
        Preferences = new PreferenceStore(
            modules.OfType<IPreferenceDeclarer>().SelectMany(m => m.Preferences),
            new FilePreferenceStorage(options.Paths.PreferencesFile, log));
        var viewActions = ViewActionRouter.ForServices(new PaneNavigator(_surface), _commands, Preferences);

        // The chat the person runs, and the GC list that fills the pane while no chat is open (docs/design/28, GC pane).
        var cursors = new FileCursorStore(options.Paths.CursorFile);
        _gcChats = new GcChatSwitch(
            gc => ChatSettingsResolver.ForGroupChat(gc, ClientServer.Current, ClientCredential.Current, Environment.GetEnvironmentVariable(ChatConnectionSettings.NameVariable)),
            cursors,
            "linux",
            options.ClientBuild,
            action => Dispatcher.UIThread.Post(action),
            log,
            remember: s => ChatSettingsResolver.Remember(options.Paths.LastGcFile, s),
            onWelcome: options.Updates.OnWelcome);
        if (options.Settings is { } settings)
        {
            _gcChats.Start(settings);
        }

        // The chat the head opens at start is selected in the rail (doc 100 section 4), and the rail answers j, k and Enter in its region.
        _gcList = new GcListViewModel(_gcChats.Open, gc => GcListViewModel.LastReadFrom(cursors, gc), _gcChats.Current?.Model, options.Settings?.GcId);
        Regions.Register(FocusRegion.Rail, _gcList.Selection);

        var context = new PaneModuleContext(Report: message => log($"Bazaar: {message}"))
            .With<IConstellationTileSource>(HttpConstellationTileSource.Create(ClientServer.Current))
            .With(LinuxConstellationGpu.Create())
            .With<IColdArchiveClient>(HttpColdArchiveClient.Create(ClientServer.Current))
            .With<ISettingsClient>(HttpSettingsClient.Create(ClientServer.Current))
            .With<Bazaar.Client.ServerAddress.ServerAddressEditor>(new Bazaar.Client.ServerAddress.ServerAddressEditor(new Bazaar.Client.ServerAddress.ServerAddressFile(Bazaar.SupportBundle.ClientDataPaths.DataDir(Environment.GetEnvironmentVariable)), Environment.GetEnvironmentVariable))
            .With<IGitSolarSource>(HttpGitSolarSource.Create(ClientServer.Current))
            .WithGitGui(ClientServer.Current)
            .WithCommunity(ClientServer.Current)
            .WithOptionalPanes(ClientServer.Current, options.Paths.StateDirectory, options.ClientBuild)
            .WithHiveGrants(_sharedWire.Requester)
            .With<PaneRefresh>(_paneRefresh)
            .With<Bazaar.Client.RyuseiFuda.Board.IKanbanBoardCommandClient>(new Bazaar.Client.RyuseiFuda.Board.WireKanbanBoardCommandClient(_sharedWire.Requester))
            .With<Bazaar.Client.RyuseiFuda.Board.IKanbanCriteriaClient>(new Bazaar.Client.RyuseiFuda.Board.WireKanbanCriteriaClient(_sharedWire.Requester))
            .With<IAgentPresenceView>(_presence)
            .WithSoulProfiles(ClientServer.Current)
            .WithCompanyGrowth(ClientServer.Current)
            .WithOwnerApproval(ClientServer.Current, LinuxClientSessions.Store, () => Window, log)
            .WithSkills(ClientServer.Current)
            .WithMemoryInbox(ClientServer.Current)
            .WithViewContext(ViewContextServices.CreateDefault(viewActions, ex => log($"Bazaar: view action failed: {ex.Message}")));
        // Chat views open an edited message's versions and group by the person's client.gc.group_window_min (docs/design/27, items 1 and 2),
        // read once at start; the visual store below also declares the key, so its saves keep it in the shared file.
        var chatSettings = new ClientSettingsStore([new(ChatGroupWindow.Key, ChatGroupWindow.DefaultText)], options.Paths.SettingsFile, log);
        var chatViews = ConfiguredChatViewFactory.ForEndpoint(ChatViewFactory.Instance, ClientServer.Current, () => ChatGroupWindow.Parse(chatSettings.GetValue(ChatGroupWindow.Key)));
        // Chat views draw attachments and can attach a card of the chosen project or a file (docs/design/27, items 6 and 7).
        var chats = Bazaar.Client.Chat.Attachments.Avalonia.AttachmentsChatViewFactory.ForEndpoint(
            ProfileCardChatViewFactory.ForEndpoint(chatViews, ClientServer.Current), ClientServer.Current, _sharedWire.Requester, options.ProjectId);
        context = context.With<IChatViewFactory>(chats).With(_gcList);
        // Dashboard rows drill into their pane or chat by running the key they show through the key layer (doc 100 section 4); until the
        // key layer is attached a row falls back to its pane.
        var dashboardDrill = new Bazaar.Client.Dashboard.DashboardDrill();
        dashboardDrill.Bind(keys => Keys?.Shell.RunMnemonic(keys) ?? false, notice => StatusBar.Notice = notice);
        context = context.With(dashboardDrill);
        if (_gcChats.Current is { } running)
        {
            context = context.With<IChatViewModel>(running.Model);
        }

        // Every module's manifest is checked the same way (doc 41 section 8); a module that fails adds nothing.
        _clientModules = [.. modules.OfType<IClientModule>().Append(new LinuxHeadModule()).Append(new SupportBundleClientModule()).Append(new SharedWireModule()).Append(new Bazaar.Client.Chat.Attachments.Avalonia.ChatAttachmentsModule())];
        Loaded = ClientModuleHost.Load(_clientModules, ClientHostFacts.Current(), log);
        if (showAthanor)
        {
            // The hosts are Avalonia controls, so this runs here on the UI thread; the commands the loaded modules contributed build the claimed-key table.
            var athanorOptions = AthanorHeadOptions.FromEnvironment(Environment.GetEnvironmentVariable, options.Paths.StateDirectory);
            _athanor = AthanorHeadComposition.Create(athanorOptions, options.Settings, Loaded.Commands, log);
            _themeSync = AthanorHeadComposition.StartTheme(athanorOptions, _athanor, log).Sync;
            context = context
                .With<IEditorHost>(_athanor.Host)
                .With<IEditorFileSource>(_athanor.Source)
                .With<IEditorDraftStore>(_athanor.Drafts);
        }

        var loadedIds = Loaded.Loaded.Select(m => m.Id).ToHashSet(StringComparer.Ordinal);
        var shipped = modules.Where(m => m is not IClientModule client || loadedIds.Contains(client.Manifest.Id));
        Registry = CalcinatoTerminalPanes.Compose(shipped, context, _terminals);

        RegisterCommands();
        _surface.Bind(Registry.Contains, ShowAsync);
        // During first run the rail waits for the session (AfterFirstRun loads it), so a load started now cannot land after that one.
        if (FirstRun is null)
        {
            LoadGcList(options.ClientBuild);
        }
        else
        {
            _gcList.ShowSignedOut();
        }

        // The update notice strip sits above the pane slot, inside the shell chrome (doc 30 section 7).
        var restart = options.Updates.CreateRestart(options.Args, () => _ = QuitAfterDisposeAsync());
        _banner = new UpdateNoticeBanner(() => RestartToApply(restart));
        _restart = restart;
        DockPanel.SetDock(_banner, Dock.Top);
        Window = new MainWindow { Content = new DockPanel { Children = { _banner, _slot } } };
        _banner.Show(options.Updates.Coordinator.Notice);
        options.Updates.Coordinator.NoticeChanged += _banner.Show;
        // No flag asked for a pane: the layout document places them (doc 41 section 4.12). With no layout the pager opens the initial pane, as before.
        Control? railView = null;
        Control? chatView = null;
        // The Terminal tab opens on a shell: a tab has no other moment to start one (the pager does it in Show).
        if (!HasPaneFlag(options) && Registry.Contains(PaneKinds.Terminal) && _terminals.SupportsLocal && _terminals.Sessions.Count == 0)
        {
            _terminals.OpenLocal();
        }

        if (!HasPaneFlag(options) && LinuxLayout.Build(Registry, options.Paths.StateDirectory, _feeds, message => log($"Bazaar: {message}"), _paneRefresh) is { View: { } layoutView } layout)
        {
            _slot.Content = layoutView;
            _layoutView = layoutView;
            ShownKind = layout.FirstKind;
            chatView = BuildChat(chats);
            railView = chatView is null ? null : GcPaneView.Rail(_gcList);
        }
        else
        {
            Show(InitialKind(options));
        }

        RegisterAthanorCommands();

        // Tinted chrome where the session composites, and a flat desktop posture; the content stays opaque (doc 93).
        // The person's settings, the desktop's animation switch and the frame-budget monitor feed the same state.
        var visualSettings = new ClientSettingsStore([.. VisualSettings.Definitions, .. ShellLayoutSettings.Definitions, new(ChatGroupWindow.Key, ChatGroupWindow.DefaultText)], options.Paths.SettingsFile, log);
        _visualSettings = visualSettings;
        var motion = new MotionSettings(MotionPlatform.Desktop);
        var materials = new LinuxMaterialEnvironmentSource();
        // The window material follows the theme actually applied (flag, environment or setting), so Paper and Graphite have no Void edge.
        VisualSettings.AppliedThemeName = () => LinuxTheme.Current;
        var windowTheme = LinuxTheme.Current is { } applied ? BundledThemes.Load(applied) : VisualSettings.LoadTheme(visualSettings);
        // Doc 100 section 2: the GC rail, the chat and the pane tabs side by side when wide, one at a time when compact, over the status
        // bar. A flagged pane (terminal, editor) fills the pane column alone. A first-run screen fills the window with the shell hidden
        // behind it until first run completes; then the shell shows, the rail reloads and the dashboard opens.
        // The pane area (update banner over the pane slot) leaves the window first: a control has one parent.
        var paneArea = Window.Content as Control;
        Window.Content = null;
        var columns = new ShellColumns(railView, chatView, paneArea, StatusBar, Regions);
        columns.Follow(visualSettings, action => Dispatcher.UIThread.Post(action));
        var visuals = ShellVisuals.InstallColumns(Window, columns, materials, new FlatPostureSource(), windowTheme, motion, firstRun: FirstRun, shown: AfterFirstRun);
        _visuals = visuals;
        var reducedMotion = new LinuxReducedMotion();
        // The control styles drop their brush transitions while the desktop asks for reduced motion (doc 101 section 3).
        ApplyReducedMotion(reducedMotion.Current);
        reducedMotion.Changed += (_, _) => Dispatcher.UIThread.Post(() => ApplyReducedMotion(reducedMotion.Current));
        var binder = VisualSettingsBinder.Start(visualSettings, materials.Settings, motion, reducedMotion, visuals.Materials, action => Dispatcher.UIThread.Post(action));
        _ = reducedMotion.RefreshAsync();
        Window.Activated += (_, _) => _ = reducedMotion.RefreshAsync();
        Window.Closed += (_, _) => binder.Dispose();

        // Direction from the locale and the screen-reader live region wrap whatever the window shows (doc 41c).
        ShellHost.Install(Window, new SystemLocaleSource(), new AnnouncementGate(TimeProvider.System));
        Window.Opened += async (_, _) => await AttachPaletteAsync();
        Window.Closed += async (_, _) => await DisposeAsync();
    }

    /// <summary>The first-run screens this start asked for (<c>--sign-in</c>, <c>--create-company</c>, <c>--first-run</c>), or null.</summary>
    internal FirstRunScreen? FirstRun { get; }

    // The shell has just shown after first run: the rail loads with the new session, the layout's live panes read their models again
    // with it (they were read signed out), and the start screen is the dashboard (doc 28 section 1), unless the dev chat or a pane
    // flag own the window.
    private void AfterFirstRun()
    {
        LoadGcList(_options.ClientBuild);
        foreach (var kind in Registry.Kinds)
        {
            _ = _paneRefresh.RefreshAsync(kind);
        }

        if (_options.Settings is null && !HasPaneFlag(_options) && Registry.Contains(PaneKinds.Dashboard))
        {
            Show(PaneKinds.Dashboard);
        }
    }

    // Reads the panes' socket for the shared chip feed; Stopped is set once the client gave up for good.
    private static ConnectionChipFeed FollowConnection(WireClient wire, StatusBarModel bar)
    {
        var feed = new ConnectionChipFeed(bar, () => new ConnectionReading(wire.IsConnected, wire.Stopped == WireClientStopReason.UpgradeRequired, wire.Stopped is not null));
        feed.Start();
        return feed;
    }

    /// <summary>The chat column: the conversation the GC rail has open (doc 100 section 2), or null when no module provides the GC pane.</summary>
    private ContentControl? BuildChat(IChatViewFactory chats)
    {
        if (!Registry.Contains(LinuxLayout.ChatKind))
        {
            return null;
        }

        return GcPaneView.Conversation(_gcList, chats);
    }

    /// <summary>Fills the GC list from the server, off the UI thread. Without a signed-in session the list says so.</summary>
    private void LoadGcList(string clientBuild)
    {
        // The dev environment (BAZAAR_SERVER, BAZAAR_TOKEN) connects the chat without a saved session; the list uses the same server and token.
        var token = _options.Settings?.Token is { Length: > 0 } devToken ? devToken : ClientCredential.Current;
        if (string.IsNullOrWhiteSpace(token) || (_options.Settings is null && ClientServer.Current.RefusalReason() is not null))
        {
            _gcList.ShowSignedOut();
            return;
        }

        var server = _options.Settings?.Server ?? EndpointWireClient.SocketUri(ClientServer.Current);
        _ = OpenFirstChatAfterLoadAsync(server, token, clientBuild);
    }

    // The list loads first; then, with no chat running, the default (or first) group chat opens so the window never starts on an empty timeline.
    private async Task OpenFirstChatAfterLoadAsync(Uri server, string token, string clientBuild)
    {
        await _gcList.LoadAsync(
            ct => GcStartChoice.FetchRailAsync(server, token, "linux", clientBuild, TimeProvider.System, ct),
            action => Dispatcher.UIThread.Post(action)).ConfigureAwait(false);
        Dispatcher.UIThread.Post(() => _gcList.OpenInitial());
    }

    /// <summary>The main window. Its content is the pane slot, wrapped by the shell chrome.</summary>
    public MainWindow Window { get; }

    /// <summary>The composed pane registry.</summary>
    public PaneRegistry Registry { get; }

    /// <summary>The device's preferences, kept in <see cref="LinuxPaths.PreferencesFile"/>.</summary>
    public PreferenceStore Preferences { get; }

    /// <summary>What the module host loaded. <see cref="ClientModuleLoadResult.Commands"/> is what the palette lists.</summary>
    public ClientModuleLoadResult Loaded { get; }

    /// <summary>The pane kind now in the window, or null before the first pane.</summary>
    public string? ShownKind { get; private set; }

    /// <summary>Runs the registered command with <paramref name="commandId"/>; a failure is logged, never thrown.</summary>
    public async Task RunCommandAsync(string commandId)
    {
        try
        {
            await _commands.RunAsync(commandId).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is NavigationException or InvalidOperationException or IOException or NotSupportedException)
        {
            _options.Log($"Bazaar: command '{commandId}' failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Switches the bundled theme live (doc 93 Themes): the token dictionary every pane binds to, and the window material and chrome, which
    /// are drawn from the theme rather than from resources. Returns the theme actually applied (an unknown name falls back to Void).
    /// </summary>
    public string SwitchTheme(string name)
    {
        var applied = LinuxTheme.Apply(Application.Current, name, _options.Log);
        _visuals?.ApplyTheme(BundledThemes.Load(applied));
        return applied;
    }

    /// <summary>Shows <paramref name="paneKind"/> in the window. Marshals to the UI thread when called from another.</summary>
    public Task ShowAsync(string paneKind, CancellationToken cancellationToken = default)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            Show(paneKind);
            return Task.CompletedTask;
        }

        return Dispatcher.UIThread.InvokeAsync(() => Show(paneKind), DispatcherPriority.Normal, cancellationToken).GetTask();
    }

    /// <summary>Builds the head for the process. Call on the UI thread.</summary>
    public static LinuxHead Create(LinuxHeadOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new LinuxHead(options);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _options.Updates.Coordinator.NoticeChanged -= _banner.Show;
        _themeSync?.Dispose();
        _presence.Dispose();
        _connectionFeed.Dispose();
        await _clientServices.DisposeAsync().ConfigureAwait(false);
        await _sharedWire.DisposeAsync().ConfigureAwait(false);
        await _gcChats.DisposeAsync().ConfigureAwait(false);

        if (_athanor is not null)
        {
            await _athanor.DisposeAsync().ConfigureAwait(false);
        }

        await _terminals.DisposeAsync().ConfigureAwait(false);
        if (_terminalWire is not null)
        {
            await _terminalWire.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static bool HasPaneFlag(LinuxHeadOptions options) =>
        options.Args.Contains(_athanorFlag, StringComparer.Ordinal)
        || options.Args.Contains("--terminal", StringComparer.Ordinal)
        || options.Args.Contains("--cold-archive", StringComparer.Ordinal);

    // With dev chat settings the window opens on the GC pane; otherwise on the Dashboard (doc 28). --terminal opens the terminal.
    private static string InitialKind(LinuxHeadOptions options) =>
        options.Args.Contains(_athanorFlag, StringComparer.Ordinal) ? AthanorPaneKinds.Editor
        : options.Args.Contains("--terminal", StringComparer.Ordinal) ? PaneKinds.Terminal
        : options.Args.Contains("--cold-archive", StringComparer.Ordinal) ? PaneKinds.ColdArchive
        : options.Settings is not null ? GcPaneViewModel.PaneKind
        : PaneKinds.Dashboard;

    private void Show(string paneKind)
    {
        if (!Registry.Contains(paneKind))
        {
            throw new NavigationException($"No module provides the pane '{paneKind}'.");
        }

        if (paneKind == PaneKinds.Terminal && _terminals.SupportsLocal && _terminals.Sessions.Count == 0)
        {
            _terminals.OpenLocal();
        }

        // A pane that has a tab in the layout opens in its tab, so the tab strip stays and the person can move between panes as before.
        if (_layoutView is not null && LayoutRenderer.TrySelect(_layoutView, paneKind))
        {
            _slot.Content = _layoutView;
            ShownKind = paneKind;
            return;
        }

        var fallback = paneKind == PaneKinds.Kanban
            ? RyuseiFudaPanes.WindowPane
            : new PaneDescriptor(paneKind, PaneTitles.For(paneKind), string.Empty, PaneEmptyModels.For(paneKind));
        if (_feeds.Has(paneKind))
        {
            _slot.Content = new TextBlock { Text = "Loading…", Margin = new Thickness(16) };
            _ = LoadPaneAsync(paneKind, fallback);
        }
        else
        {
            _slot.Content = HostPane(fallback);
        }

        ShownKind = paneKind;
    }

    // Most panes scroll in a stack. The Constellation sizes itself to the space it is given, so it sits in the slot directly: a stack or
    // scroll viewer would measure it with unlimited height and leave it at its minimum in the corner.
    private Control HostPane(PaneDescriptor descriptor) => descriptor.Kind == PaneKinds.Constellation
        ? new Border { Margin = new Thickness(16), Child = Registry.CreateView(Registry.Create(descriptor)) }
        : new ScrollViewer { Content = PaneHost.Build([descriptor], Registry) };

    /// <summary>Reads the pane's model from the server off the UI thread, then replaces the loading text if the person is still on that pane.</summary>
    private async Task LoadPaneAsync(string paneKind, PaneDescriptor fallback)
    {
        var descriptor = await Task.Run(() => _feeds.ResolveOrFallbackAsync(paneKind, fallback.Title, fallback.Model, _options.Log)).ConfigureAwait(false);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (ShownKind != paneKind || Volatile.Read(ref _disposed) != 0) return;
            _slot.Content = HostPane(descriptor);
        });
    }

    private void RegisterCommands()
    {
        foreach (var (commandId, paneKind) in LinuxHeadModule.ModuleNavigation)
        {
            _commands.Register(commandId, ct => ShowAsync(paneKind, ct));
        }

        foreach (var paneCommand in LinuxHeadModule.PaneCommands)
        {
            _commands.Register(paneCommand.Command.Id, ct => ShowAsync(paneCommand.PaneKind, ct));
        }

        // The Constellation's back, forward and zoom commands (doc 100 section 3.3.1): bring the pane into view, then act on it.
        foreach (var command in ConstellationPaneCommands.Commands)
        {
            _commands.Register(command.Id, async ct =>
            {
                if (ConstellationPaneCommands.Current() is null) await ShowAsync(PaneKinds.Constellation, ct).ConfigureAwait(true);
                ConstellationPaneCommands.TryRun(command.Id);
            });
        }

        // The result of a check shows in the notice strip, so the palette command only starts the check.
        _commands.Register(UpdateCoordinator.CheckCommandId, ct => _options.Updates.Coordinator.CheckNowAsync(ct));
        _commands.Register(UpdateCoordinator.RestartCommandId, _ =>
        {
            RestartToApply(_restart);
            return Task.CompletedTask;
        });
        _commands.Register(LinuxHeadModule.QuitCommandId, _ =>
        {
            Quit();
            return Task.CompletedTask;
        });
        _commands.Register(SupportBundleClientModule.SaveCommandId, ct =>
            Task.Run(() => SupportBundleCommands.SaveFromPalette(_options.DataDir, TimeProvider.System, _options.Log), ct));
        foreach (var command in DefaultAppCommands.All)
        {
            _commands.Register(command.Id, ct => ReportAsync(command.Title, id => DefaultAppCommands.RunAsync(id, new XdgDefaultAppRegistrar(new DefaultAppSettings { ExecPath = ExecPath() }, new SystemProcessRunner()), ct), command.Id));
        }

        foreach (var command in DefaultTerminalCommands.All)
        {
            _commands.Register(command.Id, ct => ReportAsync(command.Title, id => DefaultTerminalCommands.RunAsync(id, new XdgDefaultTerminalRegistrar(new DefaultTerminalSettings { ExecPath = ExecPath() }, new SystemProcessRunner()), ct), command.Id));
        }
    }

    // The editor commands (edopen, ednew, edsave, eddiff) are typed text plus Enter, no Ctrl chord; the dispatcher carries them out and gives the open and new prompts a window.
    private void RegisterAthanorCommands()
    {
        if (_athanorModule is null)
        {
            return;
        }

        var dispatcher = AthanorHeadComposition.CreateDispatcher(Window, _athanorModule);
        foreach (var command in Loaded.Commands.Where(c => AthanorCommandHandler.Handles(c.Id)))
        {
            _commands.Register(command.Id, async ct =>
            {
                var result = await dispatcher.DispatchAsync(command.Id, ct).ConfigureAwait(true);
                if (result.Notice is { } notice)
                {
                    _options.Log($"Command {command.Id}: {notice}");
                }
            });
        }
    }

    private static string ExecPath() => Environment.ProcessPath ?? string.Empty;

    // Registration is refused for a relative path or the dotnet host, as the command-line flags do; the notice says why.
    private async Task ReportAsync(string title, Func<string, Task<string?>> run, string commandId)
    {
        string? text;
        try
        {
            text = DefaultAppCommandLine.RefuseProcessPath(Environment.ProcessPath) ?? await run(commandId).ConfigureAwait(false);
        }
        catch (ArgumentException ex)
        {
            text = $"Refused: {ex.Message}";
        }

        _options.Log($"Bazaar: {title}: {text}");
        await Dispatcher.UIThread.InvokeAsync(() => StatusNotice.Show(Window, title, text ?? "Done."));
    }

    // Only a press of the button or the palette command gets here; a refusal is told to the user, never swallowed.
    private void RestartToApply(UpdateRestart restart)
    {
        if (restart.TryRestart() is { } refusal)
        {
            _options.Log($"Bazaar: restart refused: {refusal}");
            StatusNotice.Show(Window, "Restart to apply", refusal);
        }
    }

    // Closes the chat connection first, then shuts the lifetime down; the new process starts after Main has returned.
    private async Task QuitAfterDisposeAsync()
    {
        try
        {
            await DisposeAsync().ConfigureAwait(true);
        }
        finally
        {
            Quit();
        }
    }

    private void Quit()
    {
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.Shutdown();
        }
        else
        {
            Window.Close();
        }
    }

    private static void ApplyReducedMotion(bool reduced)
    {
        if (Application.Current is { } app)
        {
            Bazaar.Client.Theme.Avalonia.ThemeApplier.SetReducedMotion(app, reduced);
        }
    }

    // Every client module this head ships, loaded or not, and the visual settings the theme commands write (doc 41 principle 2, doc 100 section 3.2).
    private readonly IReadOnlyList<IClientModule> _clientModules;
    private readonly ClientSettingsStore _visualSettings;

    /// <summary>The key layer, once the window has opened: the palette, which-key and the routing of every key.</summary>
    internal MnemonicHeadHost? Keys { get; private set; }

    // Keyboard mnemonics, the in-window palette and which-key (doc 41, doc 100 section 3). The loaded modules' commands are what the
    // palette lists; the keys move the shell's regions and tabs and write the status bar. The key settings (client.keys.palette,
    // client.hints.delay_ms, client.keys.leader) come from the client settings file, validated, with the defaults when absent.
    private async Task AttachPaletteAsync()
    {
        var settings = new ClientSettingsStore(MnemonicKeySettings.Definitions(MnemonicKeySettings.ClientLeaderKey), _options.Paths.SettingsFile, _options.Log);
        var targets = new MnemonicKeyTargets(Regions, StatusBar)
        {
            TabRoot = () => _layoutView,
            ChatRail = new GcListChatRail(_gcList),
            Keys = MnemonicKeySettings.Read(settings.GetValue, MnemonicKeySettings.ClientLeaderKey),
            Catalog = MnemonicCatalog.FromModules(_clientModules, Loaded.Loaded.Select(m => m.Id), CanRunKeyCommand),
            VisualSettings = _visualSettings,
        };
        Keys = await MnemonicHeadHost.AttachAsync(Window, _options.Paths.MnemonicOverridesFile, targets, Loaded.Commands, log: _options.Log);
        Keys.Shell.CommandRequested += (_, command) => _ = RunKeyCommandAsync(command);
        // While first run lasts the key layer stands aside, focus or not, so no key reaches the shell hidden behind the gate.
        if (FirstRun is { IsCompleted: false } firstRun)
        {
            var keys = Keys;
            keys.Shell.Suspended = true;
            firstRun.Then(() => keys.Shell.Suspended = false);
        }

        // Space t (doc 100 section 3.3) writes client.theme; the live switch recolours the window, and the choice wins over the start flag.
        _visualSettings.Changed += (_, e) =>
        {
            if (e.Key == ClientThemeSettings.Key)
            {
                Dispatcher.UIThread.Post(() => SwitchTheme(e.Value ?? "void"));
            }
        };
    }

    // The palette marks a command it cannot run as unavailable (doc 41 principle 2): no handler, a disabled one, or a pane this head did not compose.
    private bool CanRunKeyCommand(string commandId)
    {
        var paneKind = LinuxHeadModule.ModuleNavigation.GetValueOrDefault(commandId)
            ?? LinuxHeadModule.PaneCommands.FirstOrDefault(p => p.Command.Id == commandId)?.PaneKind;
        return _commands.CanRun(commandId) && (paneKind is null || Registry.Contains(paneKind));
    }

    // A command from the keys or the palette. One no module runs here shows a notice in the status bar (doc 100 section 3.5).
    private async Task RunKeyCommandAsync(MnemonicCommand command)
    {
        // A rail command (ngc1, topgc, unread) the key layer already carried out opened the chat in the centre column and moved there
        // (doc 100 section 3.5). Running it again would open the GC list as a second rail in the pane area, as the Windows head avoids too.
        // Window regions and themes the key layer ran need nothing more either.
        if (command.Navigated)
        {
            return;
        }

        try
        {
            await _commands.RunAsync(command.CommandId).ConfigureAwait(true);
        }
        catch (NavigationException ex)
        {
            // A command a module contributed but cannot run now (disabled, its pane missing) says why; one nobody contributed says so.
            if (Loaded.Commands.Any(c => string.Equals(c.Id, command.CommandId, StringComparison.Ordinal)))
            {
                StatusBar.Notice = ex.Message;
            }
            else
            {
                StatusBar.Notice = MnemonicStatusFeed.NoHandler(WhichKey.KeyLabel(command.Typed));
            }

            _options.Log($"Bazaar: command '{command.CommandId}' failed: {ex.Message}");
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or NotSupportedException)
        {
            _options.Log($"Bazaar: command '{command.CommandId}' failed: {ex.Message}");
        }
    }
}
