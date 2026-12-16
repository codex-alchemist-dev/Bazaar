using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Bazaar.Accessibility;
using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Abstractions.Server;
using Bazaar.Client.Android.Annotation;
using Bazaar.Client.Android.Approvals;
using Bazaar.Client.Android.Push;
using Bazaar.Client.Android.Session;
using Bazaar.Client.Android.Voice;
using Bazaar.Client.Chat;
using Bazaar.Client.Chat.Abstractions;
using Bazaar.Client.Chat.Avalonia;
using Bazaar.Client.Mobile.Voice;
using Bazaar.Client.Push;
using Bazaar.Client.Push.UnifiedPush;
using Bazaar.Client.Android.Wire;
using Bazaar.Client.BackStack;
using Bazaar.Client.BackStack.Abstractions;
using Bazaar.Client.Approvals;
using Bazaar.Client.Approvals.Phone;
using Bazaar.Client.TalentPool;
using Bazaar.Client.Calendar;
using Bazaar.Client.Commands;
using Bazaar.Client.Constellation;
using Bazaar.Client.Constellation.Abstractions;
using Bazaar.Client.Core.Panes;
using Bazaar.Client.Analytics;
using Bazaar.Client.Dashboard;
using Bazaar.Client.Engines;
using Bazaar.Client.Gc;
using Bazaar.Client.PhoneCoach;
using Bazaar.Client.GitSolarSystem.Abstractions;
using Bazaar.Client.GitSolarSystem.Http;
using Bazaar.Client.GitSolarSystem.Panes;
using Bazaar.Client.Interrupts;
using Bazaar.Client.Mobile;
using Bazaar.Client.Modules;
using Bazaar.Client.Motion;
using Bazaar.Client.Motion.Avalonia;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.RyuseiFuda;
using Bazaar.Client.Settings;
using Bazaar.Client.Navigation;
using Bazaar.Client.Navigation.Abstractions;
using Bazaar.Client.Preferences;
using Bazaar.Client.Preferences.Abstractions;
using Bazaar.Client.Org;
using Bazaar.Client.RyuseiFuda.Phone;
using Bazaar.Client.Shell;
using Bazaar.Client.Theme.Avalonia;
using Bazaar.Contracts.Panes;
using Bazaar.Client.Vault;
using Bazaar.Client.Views;
using Bazaar.Contracts.Modules;
using Bazaar.Ex.Head;
using Bazaar.Localisation;

namespace Bazaar.Client.Android;

public sealed class App : Avalonia.Application, IDisposable
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public void Dispose()
    {
        _dictation?.Dispose();
        Materials?.Dispose();
        _stillControls?.Dispose();
    }

    public override void OnFrameworkInitializationCompleted()
    {
        // The client connects to the server it was built for (doc 37 section 4a). A release build without that identity fails here.
        // Provisional, pending spike S13: MainActivity declares configChanges, so rotation, fold and resize are handled in place and the view is not rebuilt (doc 29).
        // The Constellation pane fetches its tiles from the server over HTTP (POST /constellation/tiles).
        // A configured server address (the sign-in screen's Server address block, or BAZAAR_SERVER_URL) wins over the build's own server (doc 27, Connection and sync).
        var dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "bazaar");
        Bazaar.Client.ServerAddress.ServerAddressStartup.Connect(dataDir, Environment.GetEnvironmentVariable);
        StartVisualSettings();
        // Sign-in comes first (doc 29, doc 32 section 4): a device with no saved session shows the sign-in screen and builds the
        // rest once the server's handoff code is redeemed. A saved session puts its access token on ClientServer.Current before any
        // client below is built, so every HTTP and wire client sends it.
        var context = global::Android.App.Application.Context;
        Session = AndroidSession.Create(context, ClientServer.Current);
        Session.ApplyAsync().GetAwaiter().GetResult();
        var signedIn = ClientServer.Current.Credential is not null;
        var host = new ContentControl();
        Annotation = new AndroidAnnotation(host, ClientServer.Current);
        if (signedIn)
        {
            host.Content = BuildMain();
        }
        else
        {
            // The server address sits under the sign-in screen: with no session and a wrong or missing address nothing else can be reached.
            var address = new Bazaar.Client.ServerAddress.ServerAddressEditor(new Bazaar.Client.ServerAddress.ServerAddressFile(dataDir), Environment.GetEnvironmentVariable);
            address.Load();
            var signInScreen = new StackPanel { Spacing = 12 };
            signInScreen.Children.Add(Session.CreateView());
            signInScreen.Children.Add(new Expander { Header = "Server address", Content = Bazaar.Client.ServerAddress.ServerAddressView.Create(address) });
            host.Content = signInScreen;
            Session.Model.SignedIn += (_, _) => Dispatcher.UIThread.Post(() => host.Content = BuildMain());
            Dispatcher.UIThread.Post(() => _ = Session.Model.StartAsync());
        }

        // Direction from the locale and the screen-reader live region wrap the main view (doc 41c; Android has no window).
        ShellHost.Install(host, new SystemLocaleSource(), new AnnouncementGate(TimeProvider.System));

        // Mnemonics serve a hardware keyboard (a foldable or a docked phone). They start once the view has a top level to listen on.
        host.AttachedToVisualTree += (_, _) => _ = InstallMnemonicsAsync(host);

        if (ApplicationLifetime is IActivityApplicationLifetime activity)
        {
            activity.MainViewFactory = () => host;
        }
        else if (ApplicationLifetime is ISingleViewApplicationLifetime single)
        {
            single.MainView = host;
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>The sign-in parts: the screen, the sealed session and the launch-address entry the activity forwards to.</summary>
    public static AndroidSession? Session { get; private set; }

    private DictationController? _dictation;
    private GcChatSession? _chat;
    private Guid? _chatGcId;
    private IChatViewModel? _chatModel;

    /// <summary>
    /// The signed-in main view: the wire, the chat on the shared chat module, the phone shell, dictation and push. Called once a
    /// session exists, at start or right after sign-in, so every client below carries the credential.
    /// </summary>
    private PhoneShell BuildMain()
    {
        Session!.ApplyAsync().GetAwaiter().GetResult();
        var endpoint = ClientServer.Current;
        _wire?.Dispose();
        _wire = AndroidWire.Start(
            endpoint,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "bazaar"),
            "bazaar-android");
        // Client modules with no pane (offline sync) start in the background; built again after a new sign-in (docs/design/56 section 9, PROPOSED).
        _clientServices?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _clientServices = Bazaar.Client.Services.ClientServiceComposition.Create(
            Bazaar.Distribution.DistributionManifest.ReadEmbedded(typeof(App).Assembly, "Bazaar.Client.Android.distribution.json"),
            endpoint,
            Session.Store,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "bazaar"),
            Console.Error.WriteLine);
        _ = _clientServices.RunAsync();
        _chatModel = StartChat(endpoint);
        var shell = CreatePhoneShell(HttpConstellationTileSource.Create(endpoint));
        // Reduce-transparency, battery saver and client.materials reach the strip, the radial and sheets, now and on change (doc 93 Materials).
        Materials?.Dispose();
        Materials = _materials is { } source ? new PhoneMaterialsBinder(shell, new Bazaar.Client.Materials.MaterialPolicy(source), _clientSettings, source.Settings.Invalidate) : null;
        if (_chatGcId is { } gc)
        {
            _ = ShowChatTitleAsync(shell, gc);
        }

        StartDictation(shell);
        StartPush(endpoint);
        return shell;
    }

    // The GC the phone shows. How the phone learns which GC to open is not specified (doc 29 names no GC listing), so it is a
    // setting a build or the activity writes, like KanbanProjectId. With none the chat pane says so and sends nothing.
    private ChatViewModel? StartChat(ServerEndpoint endpoint)
    {
        _chatGcId = null;
        var prefs = MainActivity.Current?.GetSharedPreferences("bazaar", global::Android.Content.FileCreationMode.Private);
        if (endpoint.Credential is not { } token || !Guid.TryParse(prefs?.GetString("chat_gc_id", null), out var gc))
        {
            return null;
        }

        var server = new UriBuilder(endpoint.BaseAddress) { Scheme = endpoint.BaseAddress.Scheme == "https" ? "wss" : "ws", Path = "/ws" }.Uri;
        _chatGcId = gc;
        var settings = new ChatConnectionSettings(server, token, gc, "you");
        _chat = ChatConnection.Create(settings, _wire!.Cursors, "android", "bazaar-android");
        var model = new ChatViewModel(_chat, action => Dispatcher.UIThread.Post(action));
        _ = _chat.StartAsync();
        _chatModel = model;
        return model;
    }

    // The strip names the chat page by the chat's title, not its id (doc 100 section 5). gc.list carries the title, so it is asked once
    // over the phone's socket (the largest page the server allows); until it answers, or when it fails or does not list the chat,
    // the page reads "Chats".
    private async Task ShowChatTitleAsync(PhoneShell shell, Guid gc)
    {
        try
        {
            var reply = await new GcListSource(_wire!.Client).ListAsync(GcListSource.MaxLimit).ConfigureAwait(false);
            var title = PhonePageTitles.ChatTitleFrom(reply, gc);
            Dispatcher.UIThread.Post(() => shell.ChatTitle = title);
        }
        catch (Exception ex) when (ex is Bazaar.Client.Abstractions.Wire.WireRequestException or OperationCanceledException or IOException or InvalidOperationException or FormatException or System.Text.Json.JsonException)
        {
            Console.Error.WriteLine($"Bazaar: the chat title could not be loaded: {ex.Message}");
        }
    }

    // Recording follows the finger on the radial's centre; a release in the centre puts the transcript in the chat composer for
    // review. Nothing is sent and nothing is approved by dictation (doc 29, doc 15).
    private void StartDictation(PhoneShell shell)
    {
        _dictation?.Dispose();
        var context = global::Android.App.Application.Context;
        _dictation = new DictationController(new AudioRecordDictationRecorder(), new SpeechRecognizerTranscriber(context), null, Console.Error.WriteLine);
        _dictation.Attach(shell);
        _dictation.TranscriptReady += (_, result) => Dispatcher.UIThread.Post(() =>
        {
            if (_chatModel is { } chat)
            {
                chat.Draft = string.IsNullOrEmpty(chat.Draft) ? result.Text : $"{chat.Draft} {result.Text}";
            }
        });
    }

    // Push (doc 29 Background delivery, doc 94 PROPOSED): the receiving side only. UnifiedPush is wired through plain broadcasts.
    // FCM needs the Firebase package and the operator's google-services.json, so it is not composed (IFcmTokenSource has no
    // implementation yet). The device address is sent to the server only through IPushRegistrationSink, which the server routes
    // (device.registerPush has no payload type yet) must define; until then the registrar has no sink and nothing is sent.
    private void StartPush(ServerEndpoint endpoint)
    {
        var context = global::Android.App.Application.Context;
        var gc = context.GetSharedPreferences("bazaar", global::Android.Content.FileCreationMode.Private)?.GetString("chat_gc_id", null);
        var followed = Guid.TryParse(gc, out var id) ? new[] { Bazaar.Contracts.Wire.WireStreams.Gc(id) } : [];
        var feed = new WireClientWakeFeed(_wire!.Client, () => followed);
        UnifiedPushReceiver.Handler = new BareWakeHandler(
            new WireWakeFetcher(feed, TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(2)),
            new AndroidLocalNotifier(context));
        _ = endpoint;
    }

    /// <summary>The OS reduced-motion flag; the activity refreshes it on resume, where Android offers no simple change event.</summary>
    public static PolledOsReducedMotionSource? ReducedMotion { get; private set; }

    /// <summary>Keeps the phone chrome's materials current; the activity refreshes it on resume. Null before the main view is built.</summary>
    public static PhoneMaterialsBinder? Materials { get; private set; }

    private AndroidMaterialEnvironmentSource? _materials;

    private VisualSettingsBinder? _visual;
    private ClientSettingsStore? _clientSettings;
    private IDisposable? _stillControls;

    // The person's materials and motion level from the client settings file, the animator scale ("Remove animations") as the OS
    // flag, and the frame-budget monitor (doc 93). The phone shell has no window chrome, so no chrome binds.
    private void StartVisualSettings()
    {
        var context = global::Android.App.Application.Context;
        string directory = context.FilesDir?.AbsolutePath ?? Path.GetTempPath();
        // The coach's seen flag lives in the same file, so it survives restarts with the visual settings (doc 93).
        var settings = new ClientSettingsStore([.. VisualSettings.Definitions, .. CoachController.Definitions], Path.Combine(directory, "client-settings.json"), Console.Error.WriteLine);
        _clientSettings = settings;
        // Doc 101 section 1, doc 100 section 5: the Bazaar tokens and the Fluent mapping go in before any view is built (BAZAAR_THEME,
        // else client.theme, else Void), and again when client.theme changes, so every view recolours live. The phone profile leaves
        // out the desktop control styles: no hover, no focus ring, no desktop row heights (doc 93 "Desktop and phone split").
        HeadTheme.Apply(this, HeadTheme.ResolveName([], Environment.GetEnvironmentVariable, settings.GetValue(ClientThemeSettings.Key)), Console.Error.WriteLine, ThemeProfile.Phone);
        settings.Changed += (_, e) =>
        {
            if (e.Key == ClientThemeSettings.Key)
            {
                Dispatcher.UIThread.Post(() => HeadTheme.Apply(this, e.Value, Console.Error.WriteLine, ThemeProfile.Phone));
            }
        };
        var materials = new AndroidMaterialEnvironmentSource(context);
        _materials = materials;
        ReducedMotion = AndroidReducedMotion.Create(context);
        // With animations removed the control styles drop their brush transitions too (doc 101 section 3).
        _stillControls?.Dispose();
        _stillControls = HeadTheme.FollowReducedMotion(this, ReducedMotion, action => Dispatcher.UIThread.Post(action));
        _visual?.Dispose();
        _visual = VisualSettingsBinder.Start(settings, materials.Settings, new MotionSettings(MotionPlatform.Phone), ReducedMotion, null, action => Dispatcher.UIThread.Post(action));
    }

    private MnemonicShell? _mnemonics;
    private readonly CommandRouter _router = new();
    private readonly LatePaneNavigator _navigator = new();

    private async Task InstallMnemonicsAsync(ContentControl host)
    {
        if (_mnemonics is not null || TopLevel.GetTopLevel(host) is not { } top)
        {
            return;
        }

        try
        {
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Bazaar", MnemonicHeadSetup.OverridesFileName);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            _mnemonics = await MnemonicHeadSetup.InstallAsync(top, host, _moduleCommands, path, Console.Error.WriteLine);
            // What a chosen command does belongs to the pane module that registered a handler for it.
            _mnemonics.CommandInvoked += (_, id) =>
            {
                if (!_router.TryInvoke(id))
                {
                    Console.Error.WriteLine($"Bazaar: no pane handles mnemonic command {id}");
                }
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Console.Error.WriteLine($"Bazaar: keyboard mnemonics are off: {ex.Message}");
        }
    }

    // The commands the loaded client modules contributed, kept for the mnemonic shell.
    private IReadOnlyList<ClientCommandContribution> _moduleCommands = [];

    // The shell follows the fold posture from the running activity. The bindings stay alive for the session.
    private readonly List<IDisposable> _postureBindings = [];

    // The one socket to the company server. Kanban (and later approvals) send their wire requests through it.
    private AndroidWire? _wire;
    private Bazaar.Client.Services.ClientServiceComposition? _clientServices;

    /// <summary>
    /// The project whose board the Kanban pane shows, or null while none is chosen (the pane then says so and sends nothing).
    /// How the phone learns the project is not decided yet (doc 29 and doc 12 name no project listing), so a build sets it.
    /// </summary>
    public static Guid? KanbanProjectId { get; set; }

    /// <summary>
    /// Screenshot annotation over the HTTP blob channel (doc 29, work package 11). The radial menu is not in the head yet, so its
    /// Annotate sector will call <see cref="AndroidAnnotation.ShowAsync"/> once it is.
    /// </summary>
    public AndroidAnnotation? Annotation { get; private set; }

    private PhoneShell CreatePhoneShell(IConstellationTileSource tiles)
    {
        // The pane list is data (docs/design/BAZAAR-COMPONENTS.md, "Distribution manifests"): the embedded distribution.json names each pane module.
        var manifest = Bazaar.Distribution.DistributionManifest.ReadEmbedded(typeof(App).Assembly, "Bazaar.Client.Android.distribution.json");
        IPaneModule[] modules = [.. Bazaar.Distribution.DistributionLoader.Load<IPaneModule>(manifest).Where(m => m.Applies).Select(m => m.Instance)];
        // The four view actions (doc 41c section 6) go to the navigator, the command runner and the preference store. The surface is bound
        // once the phone shell exists. Preferences stay on this device until a wire sync is attached.
        var paneSurface = new LatePaneSurface();
        var preferences = new PreferenceStore(
            modules.OfType<IPreferenceDeclarer>().SelectMany(m => m.Preferences),
            new FilePreferenceStorage(
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Bazaar", "preferences.json"),
                Console.Error.WriteLine));
        var viewActions = ViewActionRouter.ForServices(new PaneNavigator(paneSurface), new CommandRunner(), preferences);
        // The approvals pane gets the biometric gate and the server source. With no enrolled approval key the gate is absent and the pane says so (doc 29 Approvals).
        var deviceId = MainActivity.Current?.GetSharedPreferences("bazaar", global::Android.Content.FileCreationMode.Private)?.GetString("approval_device_id", null);
        var (gate, approvals) = AndroidApprovals.Create(ClientServer.Current, () => MainActivity.Current, deviceId);
        // Talent tool grants ride the same pane, key and biometric. No enrolled owner id means no gate and no cards (doc 25, doc 32).
        var ownerHumanId = MainActivity.Current?.GetSharedPreferences("bazaar", global::Android.Content.FileCreationMode.Private)?.GetString("owner_human_id", null);
        var (grantGate, grants) = AndroidApprovals.CreateToolGrants(ClientServer.Current, () => MainActivity.Current, deviceId, ownerHumanId);
        // The Git Solar System feed has no Client.Core type, so the head hands it over through PaneModuleContext.With.
        var features = new PaneModuleContext()
            .With<ICommandRouter>(_router)
            .With<Bazaar.Client.Panes.Abstractions.IPaneNavigator>(_navigator)
            .With<IConstellationTileSource>(tiles)
            .With<IPendingApprovalSource>(approvals)
            .With<IPendingToolGrantSource>(grants)
            .With<IGitSolarSource>(HttpGitSolarSource.Create(ClientServer.Current))
            .WithOptionalPanes(ClientServer.Current, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "bazaar"), "bazaar-android")
            // The head supplies the view context; a module with view documents renders them, others keep their code-built panes (doc 41c section 11).
            .WithViewContext(ViewContextServices.CreateDefault(viewActions, ex => Console.Error.WriteLine($"Bazaar: view action failed: {ex.Message}")));
        // The GC pane takes the chat from the head, and the chat view from the shared factory, which opens an edited message's versions
        // (docs/design/27 item 1); inside the phone shell the view takes its phone profile (doc 101 section 6.1). The phone registers no
        // group window setting, so the view keeps the default. With no GC chosen yet there is no chat, and the pane says so.
        features = features.With<IChatViewFactory>(ConfiguredChatViewFactory.ForEndpoint(ChatViewFactory.Instance, ClientServer.Current, null));
        if (_chatModel is not null) features = features.With(_chatModel);
        // The enrolment card (doc 32 section 5b): shown on the approvals pane while the phone has no approval key. A successful run writes
        // approval_device_id and owner_human_id, which the next start reads above to build the gates.
        features = features.With(AndroidEnrolment.Create(ClientServer.Current, () => MainActivity.Current, Session!.Store, alreadyEnrolled: gate is not null));
        if (gate is not null) features = features.With(gate);
        if (grantGate is not null) features = features.With(grantGate);
        // Every module's manifest is checked the same way (doc 41 section 8); a module that fails adds nothing.
        var loaded = ClientModuleHost.Load(modules.OfType<IClientModule>(), ClientHostFacts.Current(), Console.Error.WriteLine);
        _moduleCommands = loaded.Commands;
        var shipped = loaded.Only(modules);
        var registry = FirstPartyPanes.CreateRegistry(shipped, features: features);
        var settings = new AndroidSettings();
        // The Kanban pane is the live board over the wire (doc 29 work package 9), not the static placeholder body.
        var board = new WireKanbanBoardClient(_wire!.Client);
        var shell = new PhoneShell(
            registry,
            FirstPartyPanes.PhonePaneBodies(
                kind => kind == PaneKinds.Kanban ? KanbanPhoneBody.Create(board, KanbanProjectId) : null,
                kind => RyuseiFudaPanes.PhoneBody(kind, registry),
                kind => GcPaneModule.PhoneBody(kind, registry),
                kind => ApprovalsPaneModule.PhoneBody(kind, registry)),
            settings.Gestures,
            settings.RadialSectors,
            // The back stack is the phone's push/pop of screens over the pager (chat to thread to profile). Nothing pushes yet; modules
            // push as their screens land, and back then runs the predictive transition (doc 93).
            history: new ScreenHistory(new ScreenEntry("chat")),
            backSource: MainActivity.Current?.BackGestures,
            settings: _clientSettings);
        _navigator.Bind(shell.ShowPane);
        shell.CanGoBackChanged += (_, can) => MainActivity.Current?.SetBackCallbackEnabled(can);
        paneSurface.Bind(
            registry.Contains,
            (kind, _) => Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
            {
                int page = shell.Pages.ToList().FindIndex(p => p.Contains(kind, StringComparer.Ordinal));
                if (page < 0)
                {
                    throw new NavigationException($"The pane '{kind}' is not on a page of this shell.");
                }

                shell.GoToPage(page);
            }).GetTask());
        var source = MainActivity.Current?.Posture;
        if (source is not null)
        {
            foreach (var old in _postureBindings)
            {
                old.Dispose();
            }
            _postureBindings.Clear();
            _postureBindings.Add(new PostureShellBinder(source, shell, WidthDp, settings.HalfOpenLayout));
        }
        return shell;
    }

    // Width of the display in dp. Zero before the activity exists, so the shell falls back to the folded layout.
    private static double WidthDp()
    {
        var metrics = MainActivity.Current?.Resources?.DisplayMetrics;
        return metrics is null ? 0 : metrics.WidthPixels / metrics.Density;
    }
}
