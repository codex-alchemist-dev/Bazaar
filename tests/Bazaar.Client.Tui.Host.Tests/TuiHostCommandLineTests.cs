using Bazaar.Client.Tui.Dashboard;
using Bazaar.Client.Tui.Tests;
using Bazaar.Server.OpsPorts;
using Bazaar.Server.WebAdmin;

namespace Bazaar.Client.Tui.Host.Tests;

public sealed class TuiHostCommandLineTests : IDisposable
{
    private static readonly IReadOnlyDictionary<string, string?> _noVariables = new Dictionary<string, string?>(StringComparer.Ordinal);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bazaar-tuihost-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private string CrashFile => Path.Combine(_dir, "crash.jsonl");

    private static TerminalEnvironment KeyTerminal(params string[] arguments) => new(false, false, null, "xterm", arguments);

    private static TuiHostEnvironment Host(
        ITerminal terminal,
        FakeWiring wiring,
        TerminalEnvironment environment,
        StringWriter output,
        StringWriter error,
        string input = "",
        Func<TimeSpan, CancellationToken, Task>? delay = null) =>
        new(terminal, new StringReader(input), output, error, environment, _noVariables, wiring, Clock: new FixedClock(FakeWiring.Now), Delay: delay);

    [Theory]
    [InlineData("--help")]
    [InlineData("-h")]
    [InlineData("help")]
    public async Task Help_prints_the_usage_and_exits_zero_without_opening_anything(string argument)
    {
        var wiring = new FakeWiring();
        var output = new StringWriter();

        var code = await TuiHostCommandLine.RunAsync([argument], Host(new ScriptedTerminal(), wiring, KeyTerminal(), output, new StringWriter()));

        Assert.Equal(TuiHostCommandLine.Ok, code);
        Assert.Contains("bazaar-tui [--plain", output.ToString(), StringComparison.Ordinal);
        Assert.Equal(0, wiring.OpsOpened);
    }

    [Theory]
    [InlineData("frobnicate")]
    [InlineData("--nope")]
    public async Task An_unknown_argument_exits_two_with_the_usage_on_stderr(string argument)
    {
        var error = new StringWriter();

        var code = await TuiHostCommandLine.RunAsync([argument], Host(new ScriptedTerminal(), new FakeWiring(), KeyTerminal(), new StringWriter(), error));

        Assert.Equal(TuiHostCommandLine.UsageOrUnreachable, code);
        Assert.Contains($"Unknown argument '{argument}'", error.ToString(), StringComparison.Ordinal);
        Assert.Contains("bazaar-tui [--plain", error.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("install")]
    [InlineData("ops")]
    public async Task The_mode_words_are_gone_so_naming_one_is_a_usage_error(string word)
    {
        var error = new StringWriter();
        var wiring = new FakeWiring();

        var code = await TuiHostCommandLine.RunAsync([word], Host(new ScriptedTerminal(), wiring, KeyTerminal(), new StringWriter(), error));

        Assert.Equal(TuiHostCommandLine.UsageOrUnreachable, code);
        Assert.Contains($"Unknown argument '{word}'", error.ToString(), StringComparison.Ordinal);
        Assert.Equal(0, wiring.OpsOpened);
    }

    [Fact]
    public async Task The_mode_flags_are_accepted_arguments()
    {
        var wiring = new FakeWiring();

        var code = await TuiHostCommandLine.RunAsync(["--plain", "--screen-reader"], Host(new ScriptedTerminal(), wiring, KeyTerminal("--plain"), new StringWriter(), new StringWriter()));

        // No database: ops reports it cannot reach it, which proves the arguments were not rejected.
        Assert.Equal(TuiHostCommandLine.UsageOrUnreachable, code);
        Assert.Equal(1, wiring.OpsOpened);
    }

    [Fact]
    public async Task Ops_without_a_reachable_database_says_so_and_exits_two()
    {
        var error = new StringWriter();

        var code = await TuiHostCommandLine.RunAsync([], Host(new ScriptedTerminal(), new FakeWiring { Ops = null }, KeyTerminal(), new StringWriter(), error));

        Assert.Equal(TuiHostCommandLine.UsageOrUnreachable, code);
        Assert.Contains("database cannot be reached", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_an_owner_it_says_setup_is_not_done_exits_two_and_opens_no_dashboard()
    {
        var (opsNoOwner, audit, _, _) = FakeWiring.OpsOver(FakeWiring.Owner, CrashFile, ownerExists: false);
        var noOwner = new FakeWiring { Ops = opsNoOwner };
        var terminal = new ScriptedTerminal();
        var error = new StringWriter();

        var code = await TuiHostCommandLine.RunAsync(["--plain"], Host(terminal, noOwner, KeyTerminal("--plain"), new StringWriter(), error));

        Assert.Equal(TuiHostCommandLine.UsageOrUnreachable, code);
        Assert.Contains("Setup is not done", error.ToString(), StringComparison.Ordinal);
        Assert.Contains("bazaar-tui-installer", error.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("Test Studio", terminal.Output, StringComparison.Ordinal);
        Assert.Empty(audit.Entries);
    }

    [Fact]
    public async Task Without_a_reachable_database_it_exits_two_and_never_offers_the_installer()
    {
        var error = new StringWriter();

        var code = await TuiHostCommandLine.RunAsync(["--plain"], Host(new ScriptedTerminal(), new FakeWiring { Ops = null }, KeyTerminal("--plain"), new StringWriter(), error));

        Assert.Equal(TuiHostCommandLine.UsageOrUnreachable, code);
        Assert.DoesNotContain("bazaar-tui-installer", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task With_no_mode_named_it_opens_the_dashboard_once_an_owner_exists()
    {
        var (ops, audit, _, _) = FakeWiring.OpsOver(FakeWiring.Owner, CrashFile, ownerExists: true, new FakeStatus());
        var wiring = new FakeWiring { Ops = ops };
        var terminal = new ScriptedTerminal();

        var code = await TuiHostCommandLine.RunAsync(["--plain"], Host(terminal, wiring, KeyTerminal("--plain"), new StringWriter(), new StringWriter()));

        Assert.Equal(TuiHostCommandLine.Ok, code);
        Assert.Contains("Test Studio", terminal.Output, StringComparison.Ordinal);
        Assert.Equal([AdminAuditKinds.SignIn, AdminAuditKinds.SignOut], audit.Entries.Select(e => e.Kind));
    }

    [Fact]
    public async Task The_plain_dashboard_signs_in_the_owner_prints_one_frame_without_escape_codes_and_signs_out()
    {
        var (ops, audit, _, sessions) = FakeWiring.OpsOver(FakeWiring.Owner, CrashFile, ownerExists: true, new FakeStatus());
        var terminal = new ScriptedTerminal();

        var code = await TuiHostCommandLine.RunAsync(["--plain"], Host(terminal, new FakeWiring { Ops = ops }, KeyTerminal("--plain"), new StringWriter(), new StringWriter()));

        Assert.Equal(TuiHostCommandLine.Ok, code);
        Assert.DoesNotContain('\u001b', terminal.Output);
        Assert.Contains("Test Studio", terminal.Output, StringComparison.Ordinal);
        Assert.Equal(0, terminal.ErasedLines);
        Assert.Equal([AdminAuditKinds.SignIn, AdminAuditKinds.SignOut], audit.Entries.Select(e => e.Kind));
        Assert.Null(await sessions.ValidateAsync("anything", FakeWiring.Now));
    }

    [Theory]
    [InlineData(true, false, null, "xterm")]
    [InlineData(false, true, null, "xterm")]
    [InlineData(false, false, "1", "xterm")]
    [InlineData(false, false, null, "dumb")]
    public async Task Output_that_is_not_a_terminal_or_a_plain_signal_takes_the_plain_dashboard_path(bool inputRedirected, bool outputRedirected, string? noColor, string term)
    {
        var (ops, _, _, _) = FakeWiring.OpsOver(FakeWiring.Owner, CrashFile, ownerExists: true, new FakeStatus());
        var terminal = new ScriptedTerminal();
        var environment = new TerminalEnvironment(inputRedirected, outputRedirected, noColor, term, []);

        var code = await TuiHostCommandLine.RunAsync([], Host(terminal, new FakeWiring { Ops = ops }, environment, new StringWriter(), new StringWriter()));

        Assert.Equal(TuiHostCommandLine.Ok, code);
        Assert.DoesNotContain('\u001b', terminal.Output);
        Assert.Contains("Test Studio", terminal.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_closed_owner_gate_exits_one_in_the_plain_path_and_audits_the_denial()
    {
        var (ops, audit, _, _) = FakeWiring.OpsOver(owner: null, CrashFile, ownerExists: true);
        var error = new StringWriter();

        var code = await TuiHostCommandLine.RunAsync(["--plain"], Host(new ScriptedTerminal(), new FakeWiring { Ops = ops }, KeyTerminal("--plain"), new StringWriter(), error));

        Assert.Equal(TuiHostCommandLine.SignInRefused, code);
        Assert.Contains("Sign-in refused", error.ToString(), StringComparison.Ordinal);
        Assert.Equal(AdminAuditKinds.Denied, Assert.Single(audit.Entries).Kind);
    }

    [Fact]
    public async Task The_full_screen_dashboard_signs_in_the_owner_and_leaves_with_ctrl_c()
    {
        var (ops, audit, _, _) = FakeWiring.OpsOver(FakeWiring.Owner, CrashFile, ownerExists: true, new FakeStatus());
        var terminal = new ScriptedTerminal(supportsKeys: true).Keys(
            new TerminalKey(TerminalKeyKind.Enter), // "Owner on this box" is the default pick
            new TerminalKey(TerminalKeyKind.Cancel));

        var code = await TuiHostCommandLine.RunAsync([], Host(terminal, new FakeWiring { Ops = ops }, KeyTerminal(), new StringWriter(), new StringWriter()));

        Assert.Equal(TuiHostCommandLine.Ok, code);
        Assert.Contains("Test Studio", terminal.Output, StringComparison.Ordinal);
        Assert.Equal([AdminAuditKinds.SignIn, AdminAuditKinds.SignOut], audit.Entries.Select(e => e.Kind));
    }

    private static TuiHostEnvironment HostWithFactory(
        ITerminal terminal, FakeWiring wiring, TerminalEnvironment environment, FullScreenDashboardFactory? factory, IReadOnlyDictionary<string, string?>? variables = null) =>
        new(terminal, new StringReader(""), new StringWriter(), new StringWriter(), environment, variables ?? _noVariables, wiring, Clock: new FixedClock(FakeWiring.Now), FullScreenDashboardFactory: factory);

    [Fact]
    public async Task A_full_screen_run_with_a_dashboard_factory_hands_it_the_ports_and_the_refresh_setting_and_returns_its_exit_code()
    {
        var (ops, _, _, _) = FakeWiring.OpsOver(FakeWiring.Owner, CrashFile, ownerExists: true, new FakeStatus());
        FullScreenDashboardRequest? seen = null;
        var terminal = new ScriptedTerminal(supportsKeys: true);
        var variables = new Dictionary<string, string?>(StringComparer.Ordinal) { ["Bazaar__Tui__RefreshSeconds"] = "12" };

        var code = await TuiHostCommandLine.RunAsync([], HostWithFactory(terminal, new FakeWiring { Ops = ops }, KeyTerminal(), (request, _) =>
        {
            seen = request;
            return Task.FromResult(1);
        }, variables));

        Assert.Equal(1, code);
        Assert.NotNull(seen);
        Assert.Same(ops.Ports, seen.Ports);
        Assert.Same(ops.SignIn, seen.SignIn);
        Assert.Equal(12, seen.RefreshSeconds);
        Assert.Equal(string.Empty, terminal.Output);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("soon")]
    [InlineData("")]
    public async Task An_unset_or_unreadable_refresh_setting_reaches_the_factory_as_null(string? value)
    {
        var (ops, _, _, _) = FakeWiring.OpsOver(FakeWiring.Owner, CrashFile, ownerExists: true, new FakeStatus());
        FullScreenDashboardRequest? seen = null;
        var variables = new Dictionary<string, string?>(StringComparer.Ordinal) { ["BAZAAR__TUI__REFRESHSECONDS"] = value };

        await TuiHostCommandLine.RunAsync([], HostWithFactory(new ScriptedTerminal(supportsKeys: true), new FakeWiring { Ops = ops }, KeyTerminal(), (request, _) =>
        {
            seen = request;
            return Task.FromResult(0);
        }, variables));

        Assert.NotNull(seen);
        Assert.Null(seen.RefreshSeconds);
    }

    [Theory]
    [InlineData(true, false, null, "xterm")]
    [InlineData(false, true, null, "xterm")]
    [InlineData(false, false, "1", "xterm")]
    [InlineData(false, false, null, "dumb")]
    public async Task Plain_modes_never_reach_the_dashboard_factory(bool inputRedirected, bool outputRedirected, string? noColor, string term)
    {
        var (ops, _, _, _) = FakeWiring.OpsOver(FakeWiring.Owner, CrashFile, ownerExists: true, new FakeStatus());
        var called = false;
        var terminal = new ScriptedTerminal();
        var environment = new TerminalEnvironment(inputRedirected, outputRedirected, noColor, term, []);

        var code = await TuiHostCommandLine.RunAsync([], HostWithFactory(terminal, new FakeWiring { Ops = ops }, environment, (_, _) =>
        {
            called = true;
            return Task.FromResult(9);
        }));

        Assert.Equal(TuiHostCommandLine.Ok, code);
        Assert.False(called);
        Assert.Contains("Test Studio", terminal.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_plain_flag_never_reaches_the_dashboard_factory()
    {
        var (ops, _, _, _) = FakeWiring.OpsOver(FakeWiring.Owner, CrashFile, ownerExists: true, new FakeStatus());
        var called = false;

        var code = await TuiHostCommandLine.RunAsync(["--plain"], HostWithFactory(new ScriptedTerminal(), new FakeWiring { Ops = ops }, KeyTerminal("--plain"), (_, _) =>
        {
            called = true;
            return Task.FromResult(9);
        }));

        Assert.Equal(TuiHostCommandLine.Ok, code);
        Assert.False(called);
    }

    [Fact]
    public async Task A_factory_that_throws_is_a_dashboard_crash_like_any_other()
    {
        var (ops, _, crashes, _) = FakeWiring.OpsOver(FakeWiring.Owner, CrashFile, ownerExists: true, new FakeStatus());
        var host = HostWithFactory(new ScriptedTerminal(supportsKeys: true), new FakeWiring { Ops = ops }, KeyTerminal(), (_, _) => throw new InvalidOperationException("secret detail"));

        var code = await TuiHostCommandLine.RunAsync([], host with { Delay = (_, _) => Task.CompletedTask });

        Assert.Equal(TuiHostCommandLine.Crashed, code);
        Assert.Equal("crashed with InvalidOperationException", Assert.Single(await crashes.ReadRecentAsync(10)).Reason);
    }

    [Fact]
    public async Task A_dashboard_crash_is_journalled_by_type_only_waits_the_bounded_delay_and_exits_three()
    {
        var (ops, _, crashes, _) = FakeWiring.OpsOver(FakeWiring.Owner, CrashFile, ownerExists: true, new FakeStatus());
        var delays = new List<TimeSpan>();
        var error = new StringWriter();
        Task Delay(TimeSpan span, CancellationToken ct)
        {
            delays.Add(span);
            return Task.CompletedTask;
        }

        var code = await TuiHostCommandLine.RunAsync([], Host(new ExplodingTerminal(), new FakeWiring { Ops = ops }, KeyTerminal(), new StringWriter(), error, delay: Delay));

        Assert.Equal(TuiHostCommandLine.Crashed, code);
        var note = Assert.Single(await crashes.ReadRecentAsync(10));
        Assert.Equal("crashed with InvalidOperationException", note.Reason);
        Assert.DoesNotContain("secret detail", note.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain("secret detail", error.ToString(), StringComparison.Ordinal);
        Assert.Equal([TimeSpan.FromMinutes(1)], delays);
    }

    [Fact]
    public async Task Repeated_crashes_follow_the_one_one_five_minute_delays()
    {
        var delays = new List<TimeSpan>();
        Task Delay(TimeSpan span, CancellationToken ct)
        {
            delays.Add(span);
            return Task.CompletedTask;
        }

        for (var run = 0; run < 4; run++)
        {
            var (ops, _, _, _) = FakeWiring.OpsOver(FakeWiring.Owner, CrashFile, ownerExists: true, new FakeStatus());
            await TuiHostCommandLine.RunAsync([], Host(new ExplodingTerminal(), new FakeWiring { Ops = ops }, KeyTerminal(), new StringWriter(), new StringWriter(), delay: Delay));
        }

        Assert.Equal([1, 1, 5, 5], delays.Select(d => (int)d.TotalMinutes));
    }

    [Fact]
    public void The_manifest_names_the_program_and_the_modules_it_needs()
    {
        var manifest = TuiHostManifest.Definition;

        Assert.Equal("tui-host", manifest.Id);
        Assert.Contains("feature:server-tui", manifest.Provides);
        Assert.Contains("ops-ports", manifest.DependsOn);
    }

    [Fact]
    public void The_program_has_no_direct_reference_to_bazaar_server_or_client_core()
    {
        var project = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "Bazaar.Client.Tui.Host", "Bazaar.Client.Tui.Host.csproj");
        var text = File.ReadAllText(project);

        Assert.DoesNotContain("Bazaar.Server\\Bazaar.Server.csproj", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Bazaar.Client.Core", text, StringComparison.Ordinal);
    }
}
