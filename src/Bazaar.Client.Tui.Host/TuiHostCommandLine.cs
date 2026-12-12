using Bazaar.Client.Tui.Dashboard;

namespace Bazaar.Client.Tui.Host;

/// <summary>Everything the command line touches outside itself, so a test runs it whole with a scripted terminal and fake wiring.</summary>
public sealed record TuiHostEnvironment(
    ITerminal Terminal,
    TextReader Input,
    TextWriter Output,
    TextWriter Error,
    TerminalEnvironment TerminalEnvironment,
    IReadOnlyDictionary<string, string?> Variables,
    ITuiHostWiring Wiring,
    TimeProvider? Clock = null,
    Func<TimeSpan, CancellationToken, Task>? Delay = null,
    FullScreenDashboardFactory? FullScreenDashboardFactory = null);

/// <summary>
/// The resident program (doc 58 section 2, Ops): the dashboard over the server's admin ports, run 24/7 after setup. It picks the
/// full-screen or plain view, builds the pieces through <see cref="ITuiHostWiring"/>, and hands them to the head that already exists
/// (<see cref="DashboardShell"/>). Full-screen runs use <see cref="TuiHostEnvironment.FullScreenDashboardFactory"/> (the Terminal.Gui
/// head, as the installer passes its own host factory) when the program passes one, and the text <see cref="DashboardShell"/> otherwise.
/// It adds no setup logic: setup is the separate installer program (<c>bazaar-tui-installer</c>).
/// </summary>
public static class TuiHostCommandLine
{
    public const int Ok = 0;
    public const int SignInRefused = 1;
    public const int UsageOrUnreachable = 2;
    public const int Crashed = 3;

    private const int _crashLookback = 20;

    public static async Task<int> RunAsync(IReadOnlyList<string> args, TuiHostEnvironment host, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(host);

        var parsed = TuiHostArguments.Parse(args);
        if (parsed.Help)
        {
            host.Output.WriteLine(TuiHostArguments.Usage);
            return Ok;
        }

        if (parsed.Error is not null)
        {
            host.Error.WriteLine(parsed.Error);
            host.Error.WriteLine(TuiHostArguments.Usage);
            return UsageOrUnreachable;
        }

        await using var wiring = await TryOpenOpsAsync(host, ct).ConfigureAwait(false);
        if (wiring is null)
        {
            host.Error.WriteLine("The server database cannot be reached. Set the database connection reference the way bazaar-admin reads it, then start again.");
            return UsageOrUnreachable;
        }

        // Doc 58 section 2: the dashboard needs an owner. Before setup there is nothing to show, so the program says so and stops.
        var owner = await OwnerExistsAsync(host, wiring, ct).ConfigureAwait(false);
        if (owner is null)
        {
            return UsageOrUnreachable;
        }

        if (owner == false)
        {
            host.Error.WriteLine("Setup is not done: no owner exists on this server yet. Run bazaar-tui-installer on this box, then start bazaar-tui again.");
            return UsageOrUnreachable;
        }

        return await OpsAsync(wiring, host, ct).ConfigureAwait(false);
    }

    private static async Task<int> OpsAsync(OpsWiring wiring, TuiHostEnvironment host, CancellationToken ct)
    {
        var clock = host.Clock ?? TimeProvider.System;
        var mode = TuiModeSelector.Select(host.TerminalEnvironment);
        var style = mode.Mode == TuiMode.FullScreen ? new TuiStyle(useColor: true) : TuiStyle.Plain;
        var shell = new DashboardShell(host.Terminal, wiring.Ports, wiring.SignIn, style, clock, actions: wiring.ActionsFor(new TerminalPromptWidgets(host.Terminal)));
        try
        {
            if (mode.Mode != TuiMode.FullScreen)
            {
                return await SnapshotAsync(shell, wiring, host, ct).ConfigureAwait(false);
            }

            // Doc 58 4c: the Terminal.Gui head when the program has one; otherwise the text path keeps working.
            return host.FullScreenDashboardFactory is { } factory
                ? await factory(new FullScreenDashboardRequest(wiring.Ports, wiring.SignIn, clock, RefreshSeconds(host.Variables), wiring.ActionsFor), ct).ConfigureAwait(false)
                : await shell.RunAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return Ok;
        }
        catch (Exception exception)
        {
            return await CrashAsync(exception, wiring, host, clock, ct).ConfigureAwait(false);
        }
    }

    /// <summary><c>Bazaar:Tui:RefreshSeconds</c> (env <c>Bazaar__Tui__RefreshSeconds</c>) as the operator wrote it; null when unset or not a number. The head clamps it to 1 to 60.</summary>
    private static int? RefreshSeconds(IReadOnlyDictionary<string, string?> variables) =>
        int.TryParse(ServerTuiWiring.ConfigurationFrom(variables)["Bazaar:Tui:RefreshSeconds"], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var seconds)
            ? seconds
            : null;

    /// <summary>
    /// The plain path: sign in as the owner on the box, print one frame, sign out. There is no code door here: a code is typed, and the
    /// plain path reads no secret.
    /// </summary>
    private static async Task<int> SnapshotAsync(DashboardShell shell, OpsWiring wiring, TuiHostEnvironment host, CancellationToken ct)
    {
        var session = await wiring.SignIn.SignInOwnerAsync(ct).ConfigureAwait(false);
        if (session is null)
        {
            host.Error.WriteLine("Sign-in refused: the owner's local gate is closed on this machine.");
            return SignInRefused;
        }

        try
        {
            var frame = await shell.RenderAsync(ct).ConfigureAwait(false);
            foreach (var line in frame.Lines)
            {
                host.Terminal.WriteLine(line);
            }

            return Ok;
        }
        finally
        {
            await wiring.SignIn.SignOutAsync(session, CancellationToken.None).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// A crash is recorded first, so the next start counts it (doc 58 section 3a), then the program waits the bounded restart delay
    /// and exits non-zero for the service manager to relaunch. Only the exception's type is recorded: its message can carry text from
    /// a port.
    /// </summary>
    private static async Task<int> CrashAsync(Exception exception, OpsWiring wiring, TuiHostEnvironment host, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        try
        {
            await wiring.Crashes.RecordAsync(new OpsCrashNote(now, "crashed with " + exception.GetType().Name), CancellationToken.None).ConfigureAwait(false);
            var times = (await wiring.Crashes.ReadRecentAsync(_crashLookback, CancellationToken.None).ConfigureAwait(false)).Select(c => c.At).ToList();
            var delay = new RestartDelayPolicy().DelayAfter(times, now);
            host.Error.WriteLine($"The dashboard crashed ({exception.GetType().Name}). Waiting {delay.TotalMinutes:0} minute(s) before it exits, so a restart is no faster.");
            await (host.Delay ?? Task.Delay)(delay, ct).ConfigureAwait(false);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // The journal itself failed: the exit code still tells the service manager.
            host.Error.WriteLine($"The dashboard crashed ({exception.GetType().Name}) and the crash could not be recorded.");
        }

        return Crashed;
    }

    /// <summary>The owner check, the same one the installer uses. Null when the database cannot answer: the program then stops, it never guesses.</summary>
    private static async Task<bool?> OwnerExistsAsync(TuiHostEnvironment host, OpsWiring wiring, CancellationToken ct)
    {
        try
        {
            return await wiring.OwnerExistsAsync(ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // The type only: a connection error can carry the connection string.
            host.Error.WriteLine("The server database could not be read (" + exception.GetType().Name + ").");
            return null;
        }
    }

    private static async Task<OpsWiring?> TryOpenOpsAsync(TuiHostEnvironment host, CancellationToken ct)
    {
        try
        {
            return await host.Wiring.OpenOpsAsync(host.Variables, ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // The type only: a connection error can carry the connection string.
            host.Error.WriteLine("The server database could not be opened (" + exception.GetType().Name + ").");
            return null;
        }
    }
}
