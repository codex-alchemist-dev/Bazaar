using Bazaar.Client.Tui;
using Bazaar.Client.Tui.Dashboard;
using Bazaar.Client.Tui.Dashboard.TerminalGui;
using Bazaar.Client.Tui.Host;
using Bazaar.Client.Tui.TerminalGui.Tests;
using Bazaar.EndToEnd.Tests.Harness;
using Terminal.Gui.Input;
using Terminal.Gui.Testing;

namespace Bazaar.EndToEnd.Tests;

/// <summary>
/// The setup-made company with the ops feed on and the status file written into a folder the TUI is told about, so the resident
/// program (doc 58 4c) reads what the running host really wrote.
/// </summary>
public sealed class ServerTuiFixture : SetupSignInFixture
{
    public string OpsDirectory => Path.Combine(DataRoot, "ops");

    protected override IEnumerable<string> ExtraKeys() =>
    [
        .. base.ExtraKeys(),
        $"--Bazaar:Ops:DataDirectory={OpsDirectory}",
        "--Bazaar:Ops:Feed:Enabled=true",
    ];

    protected override Task PrepareAsync(CancellationToken ct)
    {
        Directory.CreateDirectory(OpsDirectory);
        return Task.CompletedTask;
    }
}

/// <summary>A terminal that records lines and reads no keys: the plain path of the program, as a pipe or a script gives it.</summary>
internal sealed class RecordingTerminal : ITerminal
{
    public List<string> Lines { get; } = [];

    public bool SupportsKeys => false;

    public int Width => 80;

    public void Write(string text) => Lines.Add(text);

    public void WriteLine(string text = "") => Lines.Add(text);

    public string? ReadLine() => null;

    public TerminalKey ReadKey() => new(TerminalKeyKind.EndOfInput, '\0');

    public void EraseLinesAbove(int count)
    {
    }
}

/// <summary>
/// Doc 58 4c, "Proof": the resident program run against a real host process and a real database. The host runs with the ops feed on
/// and writes its own status file; the program is opened through the real composition root (<see cref="ServerTuiWiring"/>, the owner on
/// the box through the roles store) and drawn both on the plain path and on the Terminal.Gui head over the headless <c>ansi</c> driver.
/// </summary>
public sealed class ServerTuiTests(ServerTuiFixture env) : IClassFixture<ServerTuiFixture>
{
    private Dictionary<string, string?> Variables() => new()
    {
        ["BAZAAR__HOST__DATABASECONNECTIONREFERENCE"] = "env:TUI_E2E_DB",
        ["TUI_E2E_DB"] = env.ConnectionString,
        ["BAZAAR__OPS__DATADIRECTORY"] = env.OpsDirectory,
    };

    private async Task WaitForHostFilesAsync(CancellationToken ct)
    {
        var status = Path.Combine(env.OpsDirectory, "server-status.json");
        var events = Path.Combine(env.OpsDirectory, "health-events.jsonl");
        var logs = Path.Combine(env.OpsDirectory, "server-log.jsonl");
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (!(File.Exists(status) && File.Exists(events) && File.Exists(logs)))
        {
            Assert.True(DateTime.UtcNow < deadline, "The host wrote no ops files in 60 s:\n" + env.Host.Log);
            await Task.Delay(500, ct);
        }
    }

    [Fact]
    public async Task The_plain_program_shows_the_live_server_and_the_feed_events_from_the_real_host()
    {
        env.RequireRunning();
        var ct = TestContext.Current.CancellationToken;
        await WaitForHostFilesAsync(ct);

        var terminal = new RecordingTerminal();
        var error = new StringWriter();
        var host = new TuiHostEnvironment(
            terminal, TextReader.Null, TextWriter.Null, error,
            new TerminalEnvironment(InputRedirected: true, OutputRedirected: true, NoColor: null, Term: null, Arguments: []),
            Variables(), new ServerTuiWiring());

        var exit = await TuiHostCommandLine.RunAsync([], host, ct);

        var frame = string.Join('\n', terminal.Lines);
        Assert.True(exit == TuiHostCommandLine.Ok, $"exit {exit}\n{error}\n{frame}");
        Assert.Contains("Server:", frame);
        Assert.DoesNotContain("Server: unavailable", frame);
        Assert.Contains("up ", frame);

        // The feed's own files, read back through the TUI's real ports.
        await using var wiring = await new ServerTuiWiring().OpenOpsAsync(Variables(), ct) ?? throw new InvalidOperationException("The TUI could not open the database.");
        var events = await wiring.Ports.Events!.ReadRecentAsync(100, ct);
        Assert.Contains(events, e => e.Summary.Contains("started", StringComparison.OrdinalIgnoreCase));
        var logs = await wiring.Ports.Logs!.TailAsync(new OpsLogFilter(OpsLogLevel.Trace, null, 200), ct);
        Assert.NotEmpty(logs);
    }

    [Fact]
    public async Task The_terminal_gui_head_draws_the_real_overview_on_80_by_24_and_ctrl_c_signs_out()
    {
        env.RequireRunning();
        var ct = TestContext.Current.CancellationToken;
        await WaitForHostFilesAsync(ct);

        await using var wiring = await new ServerTuiWiring().OpenOpsAsync(Variables(), ct) ?? throw new InvalidOperationException("The TUI could not open the database.");
        var request = new FullScreenDashboardRequest(wiring.Ports, wiring.SignIn, TimeProvider.System, 1);
        string[] rows = [];
        using var session = new HeadlessSession(80, 24);
        session
            .Until(() => session.Screen.Contains("Sign in to the Bazaar server dashboard"), () => session.Application.InjectKey(Key.Enter))
            .Until(() => session.Screen.Contains("Server: ", StringComparison.Ordinal) && !session.Screen.Contains("Server: unavailable", StringComparison.Ordinal), () => rows = session.Rows)
            .Do(() => session.Application.InjectKey(Key.C.WithCtrl));

        var exit = new TerminalGuiDashboard(session.Host, request).Run(ct);

        Assert.False(session.StoppedByScriptEnd, "The overview never showed the live server:\n" + session.Screen);
        Assert.Equal(0, exit);
        Assert.Equal(24, rows.Length);
        Assert.All(rows, row => Assert.True(row.Length <= 80));
        Assert.Contains("[Health]", rows[0]);
        Assert.Contains(rows, row => row.Contains("up "));
    }

    [Fact]
    public async Task A_status_file_the_host_stopped_refreshing_reads_as_not_reporting_never_as_green()
    {
        env.RequireRunning();
        var ct = TestContext.Current.CancellationToken;
        await WaitForHostFilesAsync(ct);

        // A copy of the host's status file in a folder nothing refreshes stands in for a host that stopped writing it (the shared host keeps running).
        var stale = env.OpsDirectory + "-stale";
        Directory.CreateDirectory(stale);
        File.Copy(Path.Combine(env.OpsDirectory, "server-status.json"), Path.Combine(stale, "server-status.json"), overwrite: true);
        var variables = Variables();
        variables["BAZAAR__OPS__DATADIRECTORY"] = stale;
        await Task.Delay(TimeSpan.FromSeconds(65), ct);

        var terminal = new RecordingTerminal();
        var host = new TuiHostEnvironment(
            terminal, TextReader.Null, TextWriter.Null, TextWriter.Null,
            new TerminalEnvironment(InputRedirected: true, OutputRedirected: true, NoColor: null, Term: null, Arguments: []),
            variables, new ServerTuiWiring());

        var exit = await TuiHostCommandLine.RunAsync([], host, ct);

        var frame = string.Join('\n', terminal.Lines);
        Assert.Equal(TuiHostCommandLine.Ok, exit);
        Assert.Contains("not reporting", frame, StringComparison.OrdinalIgnoreCase);
    }
}
