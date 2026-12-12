using System.Threading.Channels;
using Bazaar.Client.Tui.TerminalGui;

namespace Bazaar.Client.Tui.Dashboard.TerminalGui;

/// <summary>
/// The resident dashboard on Terminal.Gui (doc 58 4c): <see cref="DashboardShell"/> hosted inside <see cref="TuiShell"/>. The shell
/// draws the menu bar, the banner, the status line and the "/" search; the dashboard supplies the body (the lines of
/// <see cref="DashboardShell.RenderBodyAsync"/>), the alerts (the <see cref="AlertCenter"/> state, bell once, Tab acknowledges), the
/// keys it handles (Tab, the per-screen action letters, <c>[</c>, <c>]</c> and <c>f</c> on Logs) and the outcome of the last action.
/// <para>The loop thread runs the screen; a worker task signs in (through the shell's own dialogs, so the admin code never reaches the
/// screen), reads the ports and pushes the result. It reads again every <see cref="TerminalGuiDashboardOptions.RefreshSeconds"/> and on
/// each key, and checks the session on each pass: a revoked session ends the run at once (doc 58 section 5).</para>
/// </summary>
public sealed class TerminalGuiDashboard
{
    private readonly TerminalGuiHost _host;
    private readonly FullScreenDashboardRequest _request;
    private readonly TerminalGuiDashboardOptions _options;
    // Keys a person typed while a refresh was reading the ports. A person cannot outrun 256 of them; past that the oldest go.
    private readonly Channel<Work> _work = Channel.CreateBounded<Work>(new BoundedChannelOptions(256) { SingleReader = true, FullMode = BoundedChannelFullMode.DropOldest });

    private TuiShell? _shell;
    private bool _actionsWired;
    private volatile bool _alertShowing;
    private volatile string _screen = DefaultMenus.Health;

    public TerminalGuiDashboard(TerminalGuiHost host, FullScreenDashboardRequest request, TerminalGuiDashboardOptions? options = null)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _request = request ?? throw new ArgumentNullException(nameof(request));
        _options = options ?? new TerminalGuiDashboardOptions(request.RefreshSeconds);
    }

    /// <summary>
    /// The factory a program passes to its host (as the installer passes <c>TerminalGuiHostFactory</c>): it starts Terminal.Gui, runs the
    /// dashboard on the calling thread and restores the terminal. <paramref name="driverName"/> picks a driver; null takes the platform's.
    /// </summary>
    public static FullScreenDashboardFactory Factory(string? driverName = null) => (request, ct) =>
    {
        using var host = TerminalGuiHost.Start(driverName);
        return Task.FromResult(new TerminalGuiDashboard(host, request).Run(ct));
    };

    /// <summary>The shell while <see cref="Run"/> is going, for tests.</summary>
    internal TuiShell? Shell => _shell;

    /// <summary>
    /// Signs in and shows the dashboard until Ctrl+C, an abandoned sign-in or a revoked session, and returns the exit code: 0 on a normal
    /// exit, 1 when sign-in was abandoned or the session was revoked. Blocks the calling thread, which owns the screen.
    /// </summary>
    public int Run(CancellationToken ct = default)
    {
        using var closed = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var widgets = _host.CreateLoopWidgets(closed.Token);
        var terminal = new ShellTerminal(() => _shell?.BodySize.Width ?? 80);
        var menu = new MenuBarState(DefaultMenus.Create());
        var actions = _request.ActionsFactory?.Invoke(widgets);
        _actionsWired = actions is not null;
        _dashboard = new DashboardShell(terminal, _request.Ports, _request.SignIn, TuiStyle.Plain, _request.Clock, actions: actions, widgets: widgets, menu: menu);

        var shell = _host.CreateShell(menu, new ShellOptions(_options.BellEnabled, _options.Bell));
        _shell = shell;
        shell.KeyHandler = OnKey;
        shell.Chosen += id => _work.Writer.TryWrite(new Work(Screen: id));

        var exit = 0;
        Task? worker = null;
        try
        {
            shell.RunShell(() => worker = Task.Run(async () =>
            {
                try
                {
                    exit = await WorkAsync(shell, widgets, closed.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // The screen went away (Ctrl+C or a cancelled run): nothing more to do.
                }
                finally
                {
                    shell.StopFromAnyThread();
                }
            }));
        }
        finally
        {
            // The shell is down: end the worker (it ends any dialog wait) and let it sign the session out.
            closed.Cancel();
            try
            {
                worker?.GetAwaiter().GetResult();
            }
            catch (OperationCanceledException)
            {
            }

            _shell = null;
        }

        return exit;
    }

    private DashboardShell? _dashboard;

    /// <summary>The loop thread's view of a key, offered before the menu bar. Returns true when the key is the dashboard's own.</summary>
    private bool OnKey(TerminalKey key)
    {
        // Tab acknowledges the banner whether or not a menu is open, as in the text path; Esc does too when no menu is open.
        if (key.Kind == TerminalKeyKind.Tab || (key.Kind == TerminalKeyKind.Escape && _alertShowing && _shell is { Menu.IsOpen: false }))
        {
            _work.Writer.TryWrite(new Work(Key: new TerminalKey(TerminalKeyKind.Tab)));
            return true;
        }

        if (_shell is { Menu.IsOpen: false } && key.Kind == TerminalKeyKind.Character)
        {
            var screen = _screen;
            var own = (_actionsWired && OpsActions.KeyFor(screen, key.Value) is not null)
                || (screen == DefaultMenus.Logs && key.Value is '[' or ']' or 'f' or 'F');
            if (own)
            {
                _work.Writer.TryWrite(new Work(Key: key));
                return true;
            }
        }

        // Any other key still clears the last action's outcome (doc: shown until the next key) and refreshes the body.
        _work.Writer.TryWrite(new Work());
        return false;
    }

    private async Task<int> WorkAsync(TuiShell shell, IPromptWidgets widgets, CancellationToken ct)
    {
        var dashboard = _dashboard!;
        var signIn = _request.SignIn;
        var session = await dashboard.SignInAsync(widgets, shell.SetStatus, ct).ConfigureAwait(false);
        if (session is null)
        {
            return 1;
        }

        shell.SetStatus("");
        var shown = new Shown();
        try
        {
            while (!ct.IsCancellationRequested)
            {
                // Revocation ends the session at once (doc 58 section 5): nothing more is read or drawn for it.
                if (!await signIn.IsActiveAsync(session, ct).ConfigureAwait(false))
                {
                    return 1;
                }

                await RefreshAsync(shell, dashboard, shown, ct).ConfigureAwait(false);
                foreach (var work in await NextWorkAsync(ct).ConfigureAwait(false))
                {
                    await ApplyAsync(dashboard, work, session, ct).ConfigureAwait(false);
                }
            }

            return 0;
        }
        finally
        {
            await signIn.SignOutAsync(session, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static async Task ApplyAsync(DashboardShell dashboard, Work work, OpsSession session, CancellationToken ct)
    {
        if (work.Screen is { } screen)
        {
            dashboard.Show(screen);
            dashboard.ClearLastAction();
        }
        else if (work.Key is { } key)
        {
            await dashboard.HandleKeyAsync(key, session, ct).ConfigureAwait(false);
        }
        else
        {
            dashboard.ClearLastAction();
        }
    }

    /// <summary>Waits for a key or the refresh tick, whichever comes first, and returns the keys that came (none on a tick).</summary>
    private async Task<IReadOnlyList<Work>> NextWorkAsync(CancellationToken ct)
    {
        using var wake = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var tick = Task.Delay(_options.RefreshInterval, _request.Clock, wake.Token);
        var key = _work.Reader.WaitToReadAsync(wake.Token).AsTask();
        await Task.WhenAny(tick, key).ConfigureAwait(false);
        await wake.CancelAsync().ConfigureAwait(false);
        try
        {
            await Task.WhenAll(tick, key).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // The loser of the race was cancelled on purpose.
        }

        ct.ThrowIfCancellationRequested();
        var items = new List<Work>();
        while (_work.Reader.TryRead(out var work))
        {
            items.Add(work);
        }

        return items;
    }

    private async Task RefreshAsync(TuiShell shell, DashboardShell dashboard, Shown shown, CancellationToken ct)
    {
        var (width, rows) = shell.BodySize;
        var frame = await dashboard.RenderBodyAsync(width, rows, ct).ConfigureAwait(false);
        _screen = dashboard.CurrentScreen;
        shell.SetBody(frame.Lines);

        var alerts = dashboard.Alerts;
        ShellAlert? alert = null;
        if (alerts.Banner.Count > 0)
        {
            var more = alerts.Banner.Count > 1 ? $" (+{alerts.Banner.Count - 1} more)" : "";
            alert = new ShellAlert(ShellAlertKind.Serious, alerts.Banner[0].Text + more);
        }
        else if (alerts.WinBanner.Count > 0)
        {
            var more = alerts.WinBanner.Count > 1 ? $" (+{alerts.WinBanner.Count - 1} more)" : "";
            alert = new ShellAlert(ShellAlertKind.Win, alerts.WinBanner[0].Summary + more);
        }

        // The alert center says when a new failure needs the bell; the shell rings it once.
        if (alert is not null && (alert != shown.Alert || frame.Bell))
        {
            shell.ShowAlert(alert, ring: frame.Bell);
        }
        else if (alert is null && shown.Alert is not null)
        {
            shell.AcknowledgeAlert();
        }

        shown.Alert = alert;
        _alertShowing = alert is not null;

        var status = dashboard.LastAction?.Message
            ?? (_actionsWired ? OpsActions.HintFor(dashboard.CurrentScreen) : null)
            ?? "";
        if (status != shown.Status)
        {
            shell.SetStatus(status);
            shown.Status = status;
        }
    }

    private sealed class Shown
    {
        public ShellAlert? Alert { get; set; }

        public string Status { get; set; } = "";
    }

    private sealed record Work(TerminalKey? Key = null, string? Screen = null);

    /// <summary>The terminal the dashboard shell is given: it never draws or reads through it, it only asks the width.</summary>
    private sealed class ShellTerminal(Func<int> width) : ITerminal
    {
        public bool SupportsKeys => true;

        public int Width => width();

        public void Write(string text)
        {
        }

        public void WriteLine(string text = "")
        {
        }

        public string? ReadLine() => null;

        public TerminalKey ReadKey() => new(TerminalKeyKind.EndOfInput);

        public void EraseLinesAbove(int count)
        {
        }
    }
}
