using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Bazaar.Accessibility;
using Bazaar.Client.Abstractions.Wire;
using Bazaar.Client.Chat;
using Bazaar.Client.Commands;
using Bazaar.Client.Components.Launcher;
using Bazaar.Client.Core;
using Bazaar.Client.Fonts;
using Bazaar.Client.Launcher;
using Bazaar.Client.Linux.Display;
using Bazaar.Client.Linux.Updates;
using Bazaar.Client.Preload;
using Bazaar.Client.Projects;
using Bazaar.Client.Shell;
using Bazaar.Ex.Head;
using Bazaar.Localisation;
using Bazaar.SupportBundle;

namespace Bazaar.Client.Linux;

internal static class Program
{
    // The router modules register command handlers into. This head loads no pane modules yet.
    private static readonly CommandRouter _router = new();

    private const string _clientBuild = "bazaar-linux";

    [STAThread]
    public static int Main(string[] args)
    {
        if (DefaultAppCommandLine.TryRun(args, Environment.ProcessPath, Console.Out, Console.Error) is { } defaultAppExit) { return defaultAppExit; }
        if (DefaultTerminalCommandLine.TryRun(args, Environment.ProcessPath, Console.Out, Console.Error) is { } defaultTerminalExit) { return defaultTerminalExit; }
        // Client GC: sustained low latency keeps UI frames free of blocking gen2 collections (doc 40).
        System.Runtime.GCSettings.LatencyMode = System.Runtime.GCLatencyMode.SustainedLowLatency;
        ChatConnectionSettings? settings;
        try
        {
            settings = LinuxChatSettings.Resolve(
                args,
                Environment.GetEnvironmentVariable,
                LinuxPaths.FromEnvironment(Environment.GetEnvironmentVariable, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)),
                LinuxClientSessions.Store,
                CurrentEndpoint,
                TimeProvider.System,
                LinuxClientSessions.RefreshStore,
                LinuxChatSettings.ChooseServerGc);
        }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 2;
        }

        // Headless modes (doc 37 section 4d) run before the single-instance forward and any window.
        if (SupportBundleCommands.TryRun(args, ClientDataPaths.DataDir(Environment.GetEnvironmentVariable)) is { } headlessExit)
        {
            return headlessExit;
        }

        var paths = LinuxPaths.FromEnvironment(Environment.GetEnvironmentVariable, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        // The warm process (doc 40) builds its window hidden; the window stays hidden until a forwarded launch shows it.
        var preloadStart = PreloadArguments.IsPreload(args);

        // One instance per user (doc 40): a launch that finds a running instance (warm or visible) forwards and exits.
        // The running instance shows its window when a forwarded launch arrives.
        var pipeName = LaunchPipe.DefaultName(Environment.UserName);
        var request = LaunchArgs.Parse(args);
        if (TryForward(pipeName, request))
        {
            return 0;
        }

        // Crash capture (doc 43 section 4.2) starts once this is the primary instance, so a forwarded launch never touches the sentinel.
        // The shipped consent is ask: reports are redacted and queued locally, nothing is sent (section 7.3). A clean exit removes the sentinel.
        using var crashCapture = LinuxCrashCapture.Start(ClientDataPaths.DataDir(Environment.GetEnvironmentVariable));

        int exitCode;
        using (var launcher = LauncherHost.Start(pipeName, Console.Error.WriteLine))
        {
            // One background update check shortly after start; it fails closed without a pinned key (doc 30 section 7).
            using var updates = UpdateHost.Start(Environment.GetEnvironmentVariable, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Console.Error.WriteLine);
            args = [.. LinuxClientSessions.WithAutoSignIn(args, settings is null, preloadStart)];
            var backend = DisplayBackendSelector.Select(Environment.GetEnvironmentVariable);
            // The saved session is loaded first, then the project is chosen, both before the window opens and off the UI thread (doc 93 section 8).
            // CurrentEndpoint connects the build's company server, so the credential and the project list read the right server.
            CurrentEndpoint();
            LinuxClientSessions.StartCredential(Console.Error.WriteLine);
            var projectId = new ProjectSelection(OrgDirectoryProjectSource.Create(Bazaar.Client.Abstractions.Server.ClientServer.Current), new FileProjectSelectionStore(paths.ProjectSelectionFile))
                .ResolveWithinAsync(TimeSpan.FromSeconds(3), Console.Error.WriteLine) // not motion: the theme resolve budget at start
                .GetAwaiter()
                .GetResult();
            exitCode = BuildAvaloniaApp(() => { LinuxTheme.ApplyAtStart(args, Environment.GetEnvironmentVariable, Console.Error.WriteLine); return LauncherHost.HideWhenPreloading(CreateMainWindow(settings, paths, args, updates, projectId), preloadStart); }, backend).StartWithClassicDesktopLifetime(args);
        }

        // "Restart to apply" (doc 30 section 7): the launcher pipe is released above, so the new process starts as the primary instance.
        PendingRestart.StartIfScheduled(Console.Error.WriteLine);
        return exitCode;
    }

    /// <summary>The endpoint this build was made for (doc 37 section 4a), or null when the build has none (the head then opens no chat).</summary>
    private static Bazaar.Client.Abstractions.Server.ServerEndpoint? CurrentEndpoint()
    {
        try
        {
            Bazaar.Client.ServerAddress.ServerAddressStartup.Connect(ClientDataPaths.DataDir(Environment.GetEnvironmentVariable), Environment.GetEnvironmentVariable);
            return Bazaar.Client.Abstractions.Server.ClientServer.Current;
        }
        catch (InvalidOperationException ex)
        {
            Console.Error.WriteLine($"Bazaar: {ex.Message}");
            return null;
        }
    }

    /// <summary>True when a running instance accepted the request. False when none is listening (start as primary).</summary>
    private static bool TryForward(string pipeName, LaunchRequest request)
    {
        try
        {
            // A short budget: with no running instance the connect fails at once, so a cold start pays almost nothing.
            return LaunchPipe.TryForwardAsync(pipeName, request, TimeSpan.FromMilliseconds(300), CancellationToken.None) // not motion: the single-instance hand-off budget
                .GetAwaiter()
                .GetResult();
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Builds the Avalonia app on the backend the session asks for (doc 30, section 1). An explicit X11 or Wayland choice is
    /// honoured; with no display detected, platform detection runs unchanged so the failure stays Avalonia's own.
    /// </summary>
    private static AppBuilder BuildAvaloniaApp(Func<MainWindow> createMainWindow, DisplayBackend backend)
    {
        // Skia renders and HarfBuzz shapes text (the test app builder uses Skia too); without either, Avalonia refuses to start.
        var builder = AppBuilder.Configure(() => new App(createMainWindow)).UseSkia().UseHarfBuzz().WithBazaarFonts();
        switch (backend)
        {
            case DisplayBackend.X11:
                return builder.UseX11();
            case DisplayBackend.Wayland:
                return builder.UseWayland();
            default:
                return builder.UsePlatformDetect();
        }
    }

    /// <summary>
    /// Builds the window through the pane host (doc 30 section 1). The dev chat settings from the environment still start a chat,
    /// which the GC pane shows; with none, the window opens on the Dashboard. <c>--terminal</c>, <c>--sign-in</c>,
    /// <c>--create-company</c> and <c>--first-run</c> keep working.
    /// </summary>
    private static MainWindow CreateMainWindow(ChatConnectionSettings? settings, LinuxPaths paths, IReadOnlyList<string> args, UpdateHost updates, Guid? projectId)
    {
        if (settings is null)
        {
            Console.Error.WriteLine($"No chat to open yet. Sign in, then start once with {LinuxChatSettings.DevGcFlag} <group chat id> (it is remembered), or set {ChatConnectionSettings.ServerVariable}, {ChatConnectionSettings.GcVariable} and {ChatConnectionSettings.TokenVariable}.");
        }

        var dataDir = ClientDataPaths.DataDir(Environment.GetEnvironmentVariable);
        return LinuxHead.Create(new LinuxHeadOptions(settings, paths, args, updates, dataDir, _clientBuild, Console.Error.WriteLine, projectId)).Window;
    }

    // --sign-in, --create-company and --first-run replace the window content with the first-run screens (doc 45 section 2.6).
    private static void ShowFirstRun(MainWindow window, IReadOnlyList<string> args)
    {
        if (FirstRunScreens.TryBuild(args) is { } firstRun)
        {
            window.Content = firstRun;
        }
    }

    // Keyboard mnemonics and the palette (doc 41). The person's remaps live beside the other state files.
    private static void AttachMnemonics(MainWindow window, LinuxPaths paths)
    {
        Directory.CreateDirectory(paths.StateDirectory);
        window.Opened += async (_, _) =>
        {
            var host = await MnemonicHeadHost.AttachAsync(window, Path.Combine(paths.StateDirectory, "mnemonic-overrides.json"));
            // What a chosen command does belongs to the pane module that registered a handler for it; this head loads none yet.
            host.Shell.CommandInvoked += (_, id) =>
            {
                if (!_router.TryInvoke(id))
                {
                    Console.Error.WriteLine($"Bazaar: no pane handles mnemonic command {id}");
                }
            };
        };
    }

    // `--terminal` shows the local terminal pane in place of the start content (doc 55, section 5.4).
    private static void ShowTerminalWhenAsked(MainWindow window, IReadOnlyList<string> args)
    {
        if (!args.Contains("--terminal", StringComparer.Ordinal))
        {
            return;
        }

        var sessions = CalcinatoTerminalPanes.CreateSessions();
        CalcinatoTerminalPanes.ShowTerminal(window, sessions);
        window.Closed += async (_, _) => await sessions.DisposeAsync();
    }

    // Direction from the locale and the screen-reader live region wrap whatever the window shows (doc 41c).
    private static void InstallShell(MainWindow window) =>
        ShellHost.Install(window, new SystemLocaleSource(), new AnnouncementGate(TimeProvider.System));
}
