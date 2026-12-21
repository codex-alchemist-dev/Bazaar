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
using Bazaar.Client.Athanor.Drafts;
using Bazaar.Client.Athanor.Hosting;
using Bazaar.Client.Athanor.Pane;
using Bazaar.Client.Athanor.Sources;
using Bazaar.Client.Calcinato.Panes;
using Bazaar.Client.Calendar;
using Bazaar.Client.Chat;
using Bazaar.Client.Chat.Abstractions;
using Bazaar.Client.Chat.Avalonia;
using Bazaar.Client.ColdArchive;
using Bazaar.Client.Commands;
using Bazaar.Client.CompanyGrowth.Avalonia;
using Bazaar.Client.Components.Launcher;
using Bazaar.Client.Constellation;
using Bazaar.Client.Constellation.Abstractions;
using Bazaar.Client.Core;
using Bazaar.Client.Core.Panes;
using Bazaar.Client.Dashboard;
using Bazaar.Client.DeviceApproval;
using Bazaar.Client.Engines;
using Bazaar.Client.Fonts;
using Bazaar.Client.Gc;
using Bazaar.Client.GitGui;
using Bazaar.Client.GitSolarSystem.Abstractions;
using Bazaar.Client.GitSolarSystem.Http;
using Bazaar.Client.GitSolarSystem.Panes;
using Bazaar.Client.Hive;
using Bazaar.Client.Interrupts;
using Bazaar.Client.Launcher;
using Bazaar.Client.LayoutHost;
using Bazaar.Client.Modules;
using Bazaar.Client.Motion;
using Bazaar.Client.Motion.Avalonia;
using Bazaar.Client.Navigation;
using Bazaar.Client.Org;
using Bazaar.Client.PaneFeeds;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Client.Posture;
using Bazaar.Client.Preferences;
using Bazaar.Client.Preferences.Abstractions;
using Bazaar.Client.Preload;
using Bazaar.Client.Projects;
using Bazaar.Client.RyuseiFuda;
using Bazaar.Client.Settings;
using Bazaar.Client.SharedWire;
using Bazaar.Client.Shell;
using Bazaar.Client.SignIn;
using Bazaar.Client.MemoryInbox.Avalonia;
using Bazaar.Client.Skills.Avalonia;
using Bazaar.Client.Souls;
using Bazaar.Client.Terminal.Wire;
using Bazaar.Client.Theme;
using Bazaar.Client.Vault;
using Bazaar.Client.Views;
using Bazaar.Client.Windows.Constellation;
using Bazaar.Contracts.Modules;
using Bazaar.Contracts.Panes;
using Bazaar.Ex;
using Bazaar.Ex.Head;
using Bazaar.Localisation;
using Bazaar.SupportBundle;

namespace Bazaar.Client.Windows;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        // Client GC: sustained low latency keeps UI frames free of blocking gen2 collections (doc 40).
        System.Runtime.GCSettings.LatencyMode = System.Runtime.GCLatencyMode.SustainedLowLatency;
        // Logging first, so every later line (and a failed start) lands in the client log the support bundle reads (doc 37 section 4d).
        SupportBundleCommands.InstallLog();
        // --self-check and --support-bundle run headless and exit, before the single-instance mutex and any window.
        if (SupportBundleCommands.TryRun(args, WindowsModules.Create) is { } exitCode)
        {
            Environment.ExitCode = exitCode;
            return;
        }
        // Default-app actions (doc 28, OS integration) run headless and exit. A bazaar:// launch carries its URL, never a flag.
        if (DefaultAppComposition.TryRun(args) is { } defaultAppExit)
        {
            Environment.ExitCode = defaultAppExit;
            return;
        }

        var request = LaunchArgs.Parse(args);
        var pipeName = LaunchPipe.DefaultName(Environment.UserName);
        // How long a second launch waits for the running instance to answer (doc 28, startup budgets).
        var forwardTimeout = TimeSpan.FromSeconds(2);

        // A named mutex makes the primary instance unique per user, so only one process ever listens on the pipe.
        using var singleInstance = new Mutex(initiallyOwned: true, name: $"Local\\{pipeName}", out var isPrimary);

        if (!isPrimary)
        {
            var forwarded = LaunchPipe.TryForwardAsync(pipeName, request, forwardTimeout, CancellationToken.None)
                .GetAwaiter()
                .GetResult();
            if (forwarded)
            {
                return;
            }

            // The running instance did not answer within the budget. Start without a listener and warn, as doc 28 asks.
            Console.Error.WriteLine("Bazaar: the running instance did not answer; this launch will not be forwarded.");
        }

        // Crash capture (doc 43 section 4.2) runs in the primary instance only, so a forwarded launch never touches the sentinel.
        // The shipped consent is ask: reports are redacted and queued locally, nothing is sent (section 7.3). A clean exit removes the sentinel.
        using var crashCapture = isPrimary ? WindowsCrashCapture.Start(ClientDataPaths.DataDir()) : null;
        using var launcher = isPrimary ? LauncherHost.Start(pipeName, Console.Error.WriteLine) : null;

        ChatHost? chat = null;
        // The Studio bridge (doc 20): off unless engine.studio.mcp_path (BAZAAR_STUDIO_MCP_PATH) names a Studio MCP executable.
        IAsyncDisposable? studio = null;

        // Panes come from the first-party registry; the Constellation tiles come from the company server this build was made for (doc 37 section 4a).
        Bazaar.Client.ServerAddress.ServerAddressStartup.Connect(ClientDataPaths.DataDir(Environment.GetEnvironmentVariable), Environment.GetEnvironmentVariable);
        // Every pane client sends the saved session's access token, refreshed before it expires (doc 32 section 5).
        ClientSessions.StartCredential(Console.Error.WriteLine);
        // The chat settings come after the endpoint and the saved session are known: the stored session supplies the token (doc 30).
        var chatSettings = ChatSettings(args);
        // One cursor file for every chat this head runs; the GC list reads the same cursors for its unread counts.
        var cursors = new FileCursorStore(CursorPath());
        var gcChats = new GcChatSwitch(
            gc => ChatSettingsResolver.ForGroupChat(gc, ClientServer.Current, ClientCredential.Current, Environment.GetEnvironmentVariable(ChatConnectionSettings.NameVariable)),
            cursors,
            WindowsChatSettings.DeviceClass,
            WindowsChatSettings.ClientBuild,
            action => Dispatcher.UIThread.Post(action),
            Console.Error.WriteLine,
            remember: s => ChatSettingsResolver.Remember(WindowsChatSettings.LastGcPath(), s));
        var gcList = new GcListViewModel(gcChats.Open, gc => GcListViewModel.LastReadFrom(cursors, gc));
        // The panes' one socket for requests (Hive grants). Its token comes from ServerEndpoint.Credential, the signed-in session's.
        var sharedWire = SharedWireClient.Create(ClientServer.Current, new FileCursorStore(SharedWireCursorPath()), "panes-" + Environment.MachineName.ToLowerInvariant(), "windows", "bazaar-windows");
        // Agent presence rides the panes' socket (docs/design/23): the Presence pane reads it.
        var presence = Bazaar.Client.Presence.PresenceWiring.Attach(sharedWire.Client);
        // The socket starts in CreateMainWindow, after first run when a first-run screen shows (WindowsFirstRunHandover.StartSocket).
        // Client modules with no pane (offline sync) start in the background once this device is signed in (docs/design/56 section 9, PROPOSED).
        var clientServices = Bazaar.Client.Services.ClientServiceComposition.Create(
            Bazaar.Distribution.DistributionManifest.ReadEmbedded(typeof(WindowsModules).Assembly, WindowsModules.ManifestResource),
            ClientServer.Current,
            ClientSessions.Store,
            ClientDataPaths.DataDir(Environment.GetEnvironmentVariable),
            Console.Error.WriteLine);
        _ = clientServices.RunAsync();
        // The modules load in the manifest's pager order. The default tabs (WindowsLayout) put the Dashboard, the board, Constellation and Vault
        // first, then the other panes; the GC pane is the rail and the chat column, never a tab (doc 100 section 2).
        // Panes the server describes open with the model it sends (Org, Calendar, Interrupts, Analytics, the start dashboard), never with an empty one.
        // The project the Kanban board and the Schedule pane show is chosen before the window opens, off the UI thread, within 3 s (doc 93 section 8).
        var projectId = new ProjectSelection(OrgDirectoryProjectSource.Create(ClientServer.Current), new FileProjectSelectionStore(ProjectSelectionPath()))
            .ResolveWithinAsync(TimeSpan.FromSeconds(3), Console.Error.WriteLine)
            .GetAwaiter()
            .GetResult();
        var paneFeeds = ServerPaneFeeds.Create(ClientServer.Current, "windows", projectId);
        var paneRefresh = new Bazaar.Client.Abstractions.Panes.PaneRefresh();
        var athanorModule = new AthanorPaneModule();
        var modules = WindowsModules.Create(athanorModule);
        // The four view actions (doc 41c section 6) go to the navigator, the command runner and the preference store. The surface is bound
        // once the registry and the window exist; until then a pane cannot be shown. Preferences stay on this device until a wire sync is attached.
        var paneSurface = new LatePaneSurface();
        var preferences = new PreferenceStore(
            modules.OfType<IPreferenceDeclarer>().SelectMany(m => m.Preferences),
            new FilePreferenceStorage(PreferencesPath(), Console.Error.WriteLine));
        var viewActions = ViewActionRouter.ForServices(new PaneNavigator(paneSurface), new CommandRunner(), preferences);
        // Server terminals attach over their own wire connection, made only when a server is configured and started on the first attach.
        var terminalWire = chatSettings is null
            ? null
            : ServerTerminalConnection.Create(new TerminalWireEndpoint(chatSettings.Server, chatSettings.Token, "windows", "bazaar-windows"));
        var terminals = CalcinatoTerminalPanes.CreateSessions(terminalWire?.Hub);
        // The Git Solar System feed has no Client.Core type, so the head hands it over through PaneModuleContext.With.
        var router = new CommandRouter();
        var navigator = new LatePaneNavigator();
        var features = CalcinatoTerminalPanes.AddServices(
            new PaneModuleContext()
                .With<ICommandRouter>(router)
                .With<IPaneNavigator>(navigator)
                .With<IConstellationTileSource>(HttpConstellationTileSource.Create(ClientServer.Current))
                .With(WindowsConstellationGpu.Create())
                .With<IGitSolarSource>(HttpGitSolarSource.Create(ClientServer.Current))
                .With<IColdArchiveClient>(HttpColdArchiveClient.Create(ClientServer.Current))
                .With<ISettingsClient>(HttpSettingsClient.Create(ClientServer.Current))
                .With<Bazaar.Client.ServerAddress.ServerAddressEditor>(new Bazaar.Client.ServerAddress.ServerAddressEditor(new Bazaar.Client.ServerAddress.ServerAddressFile(ClientDataPaths.DataDir(Environment.GetEnvironmentVariable)), Environment.GetEnvironmentVariable))
                .WithGitGui(ClientServer.Current)
                .WithCommunity(ClientServer.Current)
                .WithOptionalPanes(ClientServer.Current, ClientDataPaths.DataDir(Environment.GetEnvironmentVariable), WindowsChatSettings.ClientBuild)
                .WithHiveGrants(sharedWire.Requester)
                .With<Bazaar.Client.RyuseiFuda.Board.IKanbanBoardCommandClient>(new Bazaar.Client.RyuseiFuda.Board.WireKanbanBoardCommandClient(sharedWire.Requester))
                .With<Bazaar.Client.RyuseiFuda.Board.IKanbanCriteriaClient>(new Bazaar.Client.RyuseiFuda.Board.WireKanbanCriteriaClient(sharedWire.Requester))
                .With<Bazaar.Client.Abstractions.Panes.PaneRefresh>(paneRefresh)
                .With<Bazaar.Client.Presence.Abstractions.IAgentPresenceView>(presence)
                .WithSoulProfiles(ClientServer.Current)
                .WithCompanyGrowth(ClientServer.Current)
                .WithSkills(ClientServer.Current)
                .WithMemoryInbox(ClientServer.Current)
                // The head supplies the view context; a module with view documents renders them, others keep their code-built panes (doc 41c section 11).
                .WithViewContext(ViewContextServices.CreateDefault(viewActions, ex => Console.Error.WriteLine($"Bazaar: view action failed: {ex.Message}"))),
            terminals);
        features = ComposeMergeApproval(features);
        // Every module's manifest is checked the same way (doc 41 section 8); a module that fails adds nothing.
        var loaded = ClientModuleHost.Load(modules.OfType<IClientModule>().Append(new SupportBundleClientModule()).Append(new SharedWireModule()).Append(new Bazaar.Client.Chat.Attachments.Avalonia.ChatAttachmentsModule()), ClientHostFacts.Current(), Console.Error.WriteLine);
        var shipped = loaded.Only(modules);
        var showPanes = args.Contains("--panes", StringComparer.Ordinal);
        var showAthanor = args.Contains("--athanor", StringComparer.Ordinal);
        AthanorEditorServices? athanor = null;
        EditorThemeSync? themeSync = null;
        var athanorOptions = AthanorHeadOptions.FromEnvironment(Environment.GetEnvironmentVariable, AthanorHeadComposition.DefaultDataDirectory());
        var preloadStart = PreloadArguments.IsPreload(args);
        if (!preloadStart)
        {
            studio = StudioComposition.Start(
                ClientServer.Current,
                new FileCursorStore(CursorPath()),
                Environment.GetEnvironmentVariable(StudioComposition.PathVariable),
                Console.Error.WriteLine);
        }

        // The window is built on the UI thread. With chat settings it shows the dev chat; without them, the plain window.
        // With --panes it shows the Kanban and Constellation panes instead of the start content (chat keeps running).
        Window CreateMainWindow()
        {
            // Doc 101 section 1: the Bazaar token dictionary, the Fluent mapping and the control styles go in before any view is built, so
            // every token lookup resolves. The theme is --theme or BAZAAR_THEME, else the person's client.theme, else Void; the window
            // material reads the same applied name.
            var settings = new ClientSettingsStore([.. VisualSettings.Definitions, .. ShellLayoutSettings.Definitions, new(ChatGroupWindow.Key, ChatGroupWindow.DefaultText)], SettingsPath(), Console.Error.WriteLine);
            Bazaar.Client.Theme.Avalonia.HeadTheme.Apply(Application.Current, Bazaar.Client.Theme.Avalonia.HeadTheme.ResolveName(args, Environment.GetEnvironmentVariable, settings.GetValue(ClientThemeSettings.Key)), Console.Error.WriteLine);
            VisualSettings.AppliedThemeName = () => Bazaar.Client.Theme.Avalonia.HeadTheme.Current;
            if (chatSettings is not null)
            {
                chat = gcChats.Start(chatSettings);
            }

            // Doc 101 section 6, Windows first-run: the first-run screen is kept aside, not put in the window, so the window builds its
            // shell as usual; the gate below shows the screen over the hidden shell until first run completes.
            var firstRun = FirstRunScreens.TryBuild(args);
            // --- First-run handover (doc 101 section 6, as LinuxHead) ---
            // The panes' socket waits for first run: a hello sent before sign-in is refused for good, and the shell would stay offline.
            WindowsFirstRunHandover.StartSocket(firstRun, sharedWire.Start);
            // --- End first-run handover ---

            // The GC list fills the GC pane while no chat is open; it is fetched off the UI thread once the window exists.
            gcList.SetCurrentChat(chat?.Model, chatSettings?.GcId);
            // During first run the rail loads once, when first run completes (AfterFirstRun), so no signed-out load can land after it.
            void LoadRail()
            {
                var token = ClientCredential.Current;
                if (string.IsNullOrWhiteSpace(token) || ClientServer.Current.RefusalReason() is not null)
                {
                    gcList.ShowSignedOut();
                }
                else
                {
                    var server = EndpointWireClient.SocketUri(ClientServer.Current);
                    _ = gcList.LoadAsync(
                        ct => GcStartChoice.FetchRailAsync(server, token, WindowsChatSettings.DeviceClass, WindowsChatSettings.ClientBuild, TimeProvider.System, ct),
                        action => Dispatcher.UIThread.Post(action));
                }
            }

            WindowsFirstRunHandover.LoadRailAtStart(firstRun, LoadRail, gcList.ShowSignedOut);

            // The registry is built here, on the UI thread, because the editor hosts are Avalonia controls (doc 57 section 2.2).
            // The editor is composed only for --athanor, so a normal start pays nothing for the WebView2 probe (doc 40 budgets).
            if (showAthanor)
            {
                athanor = AthanorHeadComposition.Create(athanorOptions, chatSettings, loaded.Commands, Console.Error.WriteLine);
                themeSync = AthanorHeadComposition.StartTheme(athanorOptions, athanor, Console.Error.WriteLine).Sync;
            }

            // Dashboard rows drill into their pane or chat by running the key they show through the key layer, bound once it is attached (doc 100 section 4).
            var dashboardDrill = new Bazaar.Client.Dashboard.DashboardDrill();
            var registry = FirstPartyPanes.CreateRegistry(
                shipped,
                report: message => Console.Error.WriteLine($"Bazaar: {message}"),
                features: WithGcList(WithEditor(features, athanor), gcList, chat?.Model, sharedWire.Requester, projectId).With(dashboardDrill));
            CalcinatoTerminalPanes.RegisterView(registry);

            // The warm process (doc 40) builds the window hidden; a forwarded launch shows it.
            var window = LauncherHost.HideWhenPreloading(chat is null ? new MainWindow() : new MainWindow(chat.View), preloadStart);
            // The chat is the first slot of the posture layout and the panes the second, so a window of 600 dp or more shows both (doc 93).
            var chatView = window.Content as Control;
            Control? paneView = null;

            if (showAthanor)
            {
                window.ShowPanes([AthanorPaneModule.WindowPane], registry);
                paneView = window.Content as Control;
            }
            else if (showPanes)
            {
                window.ShowPanes([RyuseiFudaPanes.WindowPane, ConstellationPaneModule.WindowPane], registry);
                paneView = window.Content as Control;
            }
            else if (window.Content == chatView)
            {
                // No flag chose the panes: the layout document places them (doc 41 section 4.12).
                // With no layout the window keeps its plain start content, as before.
                // The Terminal tab opens on a shell: a tab has no other moment to start one.
                if (registry.Contains(PaneKinds.Terminal) && terminals.Sessions.Count == 0)
                {
                    terminals.OpenLocal();
                }

                if (WindowsLayout.Build(registry, Path.GetDirectoryName(CursorPath())!, paneFeeds, message => Console.Error.WriteLine($"Bazaar: {message}"), paneRefresh).View is { } layoutView)
                {
                    window.Content = layoutView;
                    paneView = layoutView;
                }
            }

            // Mica or acrylic on the window chrome and a flat desktop posture; the chat and panes are content and stay opaque (doc 93).
            // The person's theme, materials, density and motion level come from the client settings file; the OS reduced-motion flag
            // and the frame-budget monitor feed the same state (doc 93, Settings and Behaviour).
            var motion = new MotionSettings(MotionPlatform.Desktop);
            var materials = new WindowsMaterialEnvironmentSource();
            // The desktop shell of doc 100 section 2, shared with Linux: the GC rail, the chat it has open and the pane area side by side
            // when wide, one at a time when compact, over the status bar. The key layer writes the status bar model and moves the region
            // map. A first-run screen fills the window with the shell hidden behind it until first run completes.
            var statusBar = new StatusBarModel();
            // The connection chip (doc 100 section 2, doc 27) follows the head's always-on socket, the panes' shared wire: connecting,
            // live, offline with the age of what it last received, or update required when the server closed with 4426.
            var wire = sharedWire.Client;
            var connectionChip = new ConnectionChipFeed(statusBar, () => new ConnectionReading(wire.IsConnected, wire.Stopped == WireClientStopReason.UpgradeRequired, wire.Stopped is not null));
            connectionChip.Start();
            window.Closed += (_, _) => connectionChip.Dispose();
            // The pane area: the layout's tabs, the panes a flag chose, or the pane a command opens (OpenKindAsync).
            var paneArea = new ContentControl { HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch, VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Stretch };
            // The views the window shows now leave it first: a control has one parent.
            window.Content = null;
            paneArea.Content = paneView;
            // --- Rail (doc 100 sections 3.3 and 3.5) ---
            // The rail's selection is the Rail region, so j, k, gg, G and Enter move through and open chats; its ChatRail goes to the key
            // layer below, so ngc1, 3ngc, topgc and unread open real rows, as on Linux (WindowsRail).
            var rail = WindowsRail.Compose(gcList, ChatViews(sharedWire.Requester, projectId), paneArea, statusBar);
            var regions = rail.Regions;
            var columns = rail.Columns;
            // --- End rail ---
            columns.Follow(settings, action => Dispatcher.UIThread.Post(action));
            var visuals = ShellVisuals.InstallColumns(window, columns, materials, new FlatPostureSource(), VisualSettings.LoadTheme(settings), motion, firstRun: firstRun, shown: () => WindowsFirstRunHandover.AfterFirstRun(LoadRail, paneRefresh, registry.Kinds));

            // A live switch of client.theme recolours every view and the window chrome (doc 93 Themes); an explicit choice wins over the
            // start flag. The control styles drop their brush transitions while Windows asks for reduced motion (doc 101 section 3).
            settings.Changed += (_, e) =>
            {
                if (e.Key == ClientThemeSettings.Key)
                {
                    Dispatcher.UIThread.Post(() => visuals.ApplyTheme(BundledThemes.Load(Bazaar.Client.Theme.Avalonia.HeadTheme.Apply(Application.Current, e.Value, Console.Error.WriteLine))));
                }
            };
            var reducedMotion = WindowsReducedMotion.Create();
            var stillControls = Bazaar.Client.Theme.Avalonia.HeadTheme.FollowReducedMotion(Application.Current!, reducedMotion, action => Dispatcher.UIThread.Post(action));
            var binder = VisualSettingsBinder.Start(settings, materials.Settings, motion, reducedMotion, visuals.Materials, action => Dispatcher.UIThread.Post(action));
            window.Activated += (_, _) => reducedMotion.Refresh();
            window.Closed += (_, _) =>
            {
                binder.Dispose();
                stillControls.Dispose();
            };

            // A pane the server describes loads its model first (off the UI thread); the rest open as before.
            async Task OpenKindAsync(string kind, CancellationToken cancellationToken)
            {
                var descriptor = await Task.Run(
                    () => paneFeeds.ResolveOrFallbackAsync(kind, kind, PaneEmptyModels.For(kind), message => Console.Error.WriteLine($"Bazaar: {message}"), cancellationToken),
                    cancellationToken);
                await Dispatcher.UIThread.InvokeAsync(() => ShowPane(descriptor));
            }

            // A pane opens in its tab when the layout has one, otherwise in the pane area, so the rail, chat and status bar stay.
            // During first run the pane opens behind the gate, so the first-run screen keeps the window.
            void ShowPane(PaneDescriptor descriptor)
            {
                if (paneArea.Content is not Control layout || !LayoutRenderer.TrySelect(layout, descriptor.Kind))
                {
                    paneArea.Content = new ScrollViewer { Content = PaneHost.Build([descriptor], registry) };
                }
            }

            paneSurface.Bind(registry.Contains, OpenKindAsync);

            // The start screen is the dashboard of what changed while away (doc 28 section 1), unless the dev chat or a pane switch own the
            // window. After first run it opens as the shell shows, once the person is signed in.
            if (chat is null && !showPanes && !showAthanor && registry.Contains(PaneKinds.Dashboard))
            {
                if (firstRun is null)
                {
                    _ = OpenKindAsync(PaneKinds.Dashboard, CancellationToken.None);
                }
                else
                {
                    firstRun.Then(() => _ = OpenKindAsync(PaneKinds.Dashboard, CancellationToken.None));
                }
            }

            // Direction from the locale and the screen-reader live region wrap whatever the window now shows (doc 41c).
            ShellHost.Install(window, new SystemLocaleSource(), new AnnouncementGate(TimeProvider.System));
            // A mnemonic command that opens a pane shows that pane in this window (the same view --panes builds).
            navigator.Bind(kind =>
            {
                _ = OpenKindAsync(kind, CancellationToken.None);
                return true;
            });

            // Keyboard mnemonics, the in-window palette and which-key (doc 41, doc 100 section 3): one key layer on the window. The
            // person's remaps live beside the cursor file; the key settings (client.keys.palette, client.hints.delay_ms,
            // windows.keys.leader) come from the client settings file. The keys write the shell's status bar and move its regions.
            window.Opened += async (_, _) =>
            {
                // The editor commands (edopen, ednew, edsave, eddiff) are typed text plus Enter, no Ctrl chord; with --athanor they run through the editor's dispatcher.
                var dispatcher = showAthanor ? AthanorHeadComposition.CreateDispatcher(window, athanorModule) : null;
                var keySettings = new ClientSettingsStore(MnemonicKeySettings.Definitions(MnemonicKeySettings.WindowsLeaderKey), SettingsPath(), Console.Error.WriteLine);
                var targets = new MnemonicKeyTargets(regions, statusBar)
                {
                    TabRoot = () => paneArea.Content as Control ?? paneView,
                    // Rail: topgc and unread read the GC list through the shared adapter (doc 100 section 3.5).
                    ChatRail = rail.ChatRail,
                    Keys = MnemonicKeySettings.Read(keySettings.GetValue, MnemonicKeySettings.WindowsLeaderKey),
                    // The palette lists every command this head ships, loaded or not, and marks what cannot run here (doc 41 principle 2);
                    // the theme commands (Space t, doc 100 section 3.2) write client.theme into the visual settings.
                    Catalog = MnemonicCatalog.FromModules(
                        [.. modules.OfType<IClientModule>(), new SupportBundleClientModule(), new SharedWireModule(), new Bazaar.Client.Chat.Attachments.Avalonia.ChatAttachmentsModule()],
                        loaded.Loaded.Select(m => m.Id),
                        id => id == SupportBundleClientModule.SaveCommandId || router.IsHandled(id) || (dispatcher?.Handles(id) ?? false)),
                    VisualSettings = settings,
                };
                var head = await MnemonicHeadHost.AttachAsync(
                    window,
                    Path.Combine(Path.GetDirectoryName(CursorPath())!, "mnemonic-overrides.json"),
                    targets,
                    loaded.Commands,
                    log: Console.Error.WriteLine);
                RouteCommands(head, router, dispatcher, modules);
                dashboardDrill.Bind(head.Shell.RunMnemonic, notice => statusBar.Notice = notice);
                // While first run lasts the key layer stands aside, focus or not, so no key reaches the shell hidden behind the gate.
                if (firstRun is { IsCompleted: false })
                {
                    head.Shell.Suspended = true;
                    firstRun.Then(() => head.Shell.Suspended = false);
                }
            };
            return window;
        }

        try
        {
            BuildAvaloniaApp(CreateMainWindow).StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            themeSync?.Dispose();
            gcChats.DisposeAsync().AsTask().GetAwaiter().GetResult();
            athanor?.DisposeAsync().AsTask().GetAwaiter().GetResult();
            studio?.DisposeAsync().AsTask().GetAwaiter().GetResult();
            presence.Dispose();
            clientServices.DisposeAsync().AsTask().GetAwaiter().GetResult();
            sharedWire.DisposeAsync().AsTask().GetAwaiter().GetResult();
            terminals.DisposeAsync().AsTask().GetAwaiter().GetResult();
            terminalWire?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    /// <summary>
    /// Registers the merge identity and approver for the saved session (doc 52, Merge identity). Runs off the calling thread with a
    /// short budget; any failure, or no session, leaves both out and the merge card says this client cannot approve.
    /// </summary>
    private static PaneModuleContext ComposeMergeApproval(PaneModuleContext features)
    {
        try
        {
            using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var whoAmI = new HttpWhoAmIClient(ClientServer.Current.CreateHttpClient());
            return MergeSessionResolver
                .ComposeAsync(features, ClientSessions.Store, whoAmI, WindowsDeviceApprovalPlatform.TryCreate(), cancellationToken: budget.Token, skills: Bazaar.Client.Skills.HttpSkillsClient.Create(ClientServer.Current))
                .GetAwaiter()
                .GetResult();
        }
        catch (Exception exception) when (exception is OperationCanceledException or InvalidOperationException or HttpRequestException)
        {
            Console.Error.WriteLine("Bazaar: merge approval is not available.");
            return features;
        }
    }

    /// <summary>
    /// The services the head hands the feature modules for the editor. Without <paramref name="athanor"/> the editor is the plain-text
    /// host over the offline source, which costs nothing at start; with it (<c>--athanor</c>) the editor is what
    /// <see cref="AthanorHeadComposition"/> chose (doc 57 section 2.2).
    /// </summary>
    internal static PaneModuleContext WithEditor(PaneModuleContext context, AthanorEditorServices? athanor) =>
        athanor is null
            ? context
                .With<IEditorHost>(new PlainTextFallbackHost())
                .With<IEditorFileSource>(new OfflineEditorFileSource())
                .With<IEditorDraftStore>(new FileEditorDraftStore(AthanorDraftsPath(), TimeProvider.System))
            : context
                .With<IEditorHost>(athanor.Host)
                .With<IEditorFileSource>(athanor.Source)
                .With<IEditorDraftStore>(athanor.Drafts);

    /// <summary>The services the head hands the feature modules, with the editor services from <see cref="WithEditor"/>.</summary>
    internal static PaneModuleContext CreateFeatures(IConstellationTileSource? tiles, AthanorEditorServices? athanor = null)
    {
        // The Git Solar System feed has no Client.Core type, so the head hands it over through PaneModuleContext.With.
        var context = WithEditor(new PaneModuleContext(), athanor)
            .With(WindowsConstellationGpu.Create())
            .With<IGitSolarSource>(HttpGitSolarSource.Create(ClientServer.Current))
            .WithGitGui(ClientServer.Current);
        return tiles is null ? context : context.With(tiles);
    }

    private static string AthanorDraftsPath() =>
        Path.Combine(AthanorHeadComposition.DefaultDataDirectory(), "athanor-drafts");

    /// <summary>
    /// Chat settings for this launch: the environment and <c>--dev-gc</c> first, then the saved session (doc 30). Null means no chat;
    /// a bad value is reported and starts without a chat.
    /// </summary>
    private static ChatConnectionSettings? ChatSettings(IReadOnlyList<string> args)
    {
        try
        {
            return WindowsChatSettings.Resolve(args, Environment.GetEnvironmentVariable, ClientSessions.Store, () => ClientServer.Current, WindowsChatSettings.LastGcPath(), TimeProvider.System);
        }
        catch (ArgumentException exception)
        {
            Console.Error.WriteLine(exception.Message);
            return null;
        }
    }

    /// <summary>Chat views draw attachments and can attach a card of the chosen project or a file (docs/design/27, items 6 and 7).</summary>
    private static Bazaar.Client.Chat.Attachments.Avalonia.AttachmentsChatViewFactory ChatViews(Bazaar.Client.Abstractions.Wire.IWireRequester requests, Guid? projectId) =>
        Bazaar.Client.Chat.Attachments.Avalonia.AttachmentsChatViewFactory.ForEndpoint(
            ProfileCardChatViewFactory.ForEndpoint(ConfiguredChatViews(), ClientServer.Current), ClientServer.Current, requests, projectId);

    // Chat views open an edited message's versions and group by the person's client.gc.group_window_min (docs/design/27, items 1 and 2),
    // read when the views are made; the visual store also declares the key, so its saves keep it in the shared file.
    private static ConfiguredChatViewFactory ConfiguredChatViews()
    {
        var settings = new ClientSettingsStore([new(ChatGroupWindow.Key, ChatGroupWindow.DefaultText)], SettingsPath(), Console.Error.WriteLine);
        return ConfiguredChatViewFactory.ForEndpoint(ChatViewFactory.Instance, ClientServer.Current, () => ChatGroupWindow.Parse(settings.GetValue(ChatGroupWindow.Key)));
    }

    /// <summary>Adds the GC list and the chat the head runs to the pane services, so the GC pane shows them (docs/design/28, GC pane).</summary>
    private static PaneModuleContext WithGcList(PaneModuleContext context, GcListViewModel list, IChatViewModel? chat, Bazaar.Client.Abstractions.Wire.IWireRequester requests, Guid? projectId)
    {
        var withList = context.With<IChatViewFactory>(ChatViews(requests, projectId)).With(list);
        return chat is null ? withList : withList.With<IChatViewModel>(chat);
    }

    // What a chosen command does belongs to the pane module that registered a handler for it; with --athanor the editor's dispatcher
    // takes its commands, and "Save support bundle" (doc 37 section 4d) is written off the UI thread with its path in the client log.
    // A command nobody runs shows a notice in the status bar (doc 100 section 3.5).
    private static void RouteCommands(MnemonicHeadHost host, CommandRouter router, ClientCommandDispatcher? dispatcher, IPaneModule[] modules) =>
        host.Shell.CommandRequested += async (_, command) =>
        {
            var id = command.CommandId;
            try
            {
                if (id == SupportBundleClientModule.SaveCommandId)
                {
                    _ = Task.Run(() => SupportBundleCommands.SaveFromPalette(modules, ClientDataPaths.DataDir(), TimeProvider.System, Console.Error.WriteLine));
                    return;
                }

                if (router.TryInvoke(id))
                {
                    return;
                }

                if (dispatcher is not null && await dispatcher.DispatchAsync(id) is { Handled: true } result)
                {
                    if (result.Notice is { } notice)
                    {
                        Console.Error.WriteLine($"Command {id}: {notice}");
                    }

                    return;
                }

                // A rail command the key layer already carried out needs no pane here.
                if (command.Navigated)
                {
                    return;
                }

                if (host.Targets is { } targets)
                {
                    targets.StatusBar.Notice = MnemonicStatusFeed.NoHandler(WhichKey.KeyLabel(command.Typed));
                }

                Console.Error.WriteLine($"Bazaar: no pane handles mnemonic command {id}");
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // An async handler must not throw: the exception would end the client.
                Console.Error.WriteLine($"Bazaar: command {id} failed: {ex.Message}");
            }
        };

    private static string SettingsPath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Bazaar", "client-settings.json");

    private static string PreferencesPath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Bazaar", "preferences.json");

    private static string ProjectSelectionPath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Bazaar", "project-selection.json");
    private static string SharedWireCursorPath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Bazaar", "panes-cursors.json");

    private static string CursorPath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Bazaar", "cursors.json");

    private static AppBuilder BuildAvaloniaApp(Func<Window> createMainWindow) =>
        AppBuilder.Configure(() => new App(createMainWindow)).UsePlatformDetect().WithBazaarFonts();
}
