using Bazaar.Client.Tui.Dashboard.TerminalGui;
using Bazaar.Client.Tui.Dashboard.Tests;
using Bazaar.Client.Tui.TerminalGui.Tests;
using Bazaar.Server.WebAdmin;
using Microsoft.Extensions.Time.Testing;
using Terminal.Gui.Input;
using Terminal.Gui.Testing;

namespace Bazaar.Client.Tui.Dashboard.TerminalGui.Tests;

internal sealed class CountingKodo : IAdminKodoSource
{
    private int _reads;

    public AdminKodoView View { get; set; } = new(90, [], []);

    public int Reads => Volatile.Read(ref _reads);

    public Task<AdminKodoView> GetAsync(CancellationToken ct = default)
    {
        Interlocked.Increment(ref _reads);
        return Task.FromResult(View);
    }
}

/// <summary>Everything one dashboard run needs, over fake ports and a fake clock.</summary>
internal sealed class Rig
{
    private const string _adminCode = "ZX9Q-7731";

    private int _bells;

    public Rig(bool ownerGateOpen = true, bool withActions = false, int? refreshSeconds = null)
    {
        var other = new AdminIdentity(Guid.NewGuid(), Samples.Owner.Kind, Guid.NewGuid());
        SignIn = new OpsSignIn(
            new FakeOwnerGate(ownerGateOpen ? Samples.Owner : null), new FakeRedeemer(_adminCode, other), Sessions, new FakeAuthorizer(true), Audit, Clock);
        Ports = new OpsPorts(Status: new FakeStatus(Samples.Status()), Kodo: Kodo, Events: new FakeEvents(), Logs: Logs);
        Request = new FullScreenDashboardRequest(
            Ports,
            SignIn,
            Clock,
            refreshSeconds,
            withActions ? widgets => new OpsActions(Ports, new OpsWritePorts(), null, Audit, SignIn, widgets) : null);
    }

    public static string AdminCode => _adminCode;

    public FakeTimeProvider Clock { get; } = new(Samples.Now);

    public FakeSessions Sessions { get; } = new();

    public RecordingAudit Audit { get; } = new();

    public CountingKodo Kodo { get; } = new();

    public FakeLogs Logs { get; } = new(
        new OpsLogLine(Samples.Now, OpsLogLevel.Debug, "gw", "chatty"),
        new OpsLogLine(Samples.Now, OpsLogLevel.Error, "gw", "broke"));

    public OpsSignIn SignIn { get; }

    public OpsPorts Ports { get; }

    public FullScreenDashboardRequest Request { get; }

    public int Bells => Volatile.Read(ref _bells);

    public TerminalGuiDashboard Dashboard(HeadlessSession session) =>
        new(session.Host, Request, new TerminalGuiDashboardOptions(Request.RefreshSeconds, BellEnabled: true, Bell: () => Interlocked.Increment(ref _bells)));

    public static AdminKodoView Failing => new(10, [new("db", "failing", "lost")], []);

    /// <summary>Presses Enter on the sign-in dialog (the owner on the box is the default) once it is up.</summary>
    public static HeadlessSession SignInAsOwner(HeadlessSession session) =>
        session.Until(() => session.Screen.Contains("Sign in to the Bazaar server dashboard"), () => session.Application.InjectKey(Key.Enter));

    /// <summary>Steps the fake clock one refresh period at a time, each loop turn, until <paramref name="done"/> holds (the worker may not have started its wait yet).</summary>
    public HeadlessSession AdvanceUntil(HeadlessSession session, Func<bool> done) =>
        session.Until(() =>
        {
            Clock.Advance(TimeSpan.FromSeconds(5));
            return done();
        }, () => { });

    public static bool OnScreen(HeadlessSession session, string text) => session.Screen.Contains(text, StringComparison.Ordinal);
}

public class TerminalGuiDashboardTests
{
    [Fact]
    public void The_overview_appears_on_80_by_24_with_the_menu_bar_banner_row_and_status_line_around_it()
    {
        var rig = new Rig();
        using var session = new HeadlessSession(80, 24);
        string[] rows = [];
        Rig.SignInAsOwner(session)
            .Until(() => Rig.OnScreen(session, "Server: Bazaar 0.1.1"), () => rows = session.Rows);

        var exit = rig.Dashboard(session).Run(TestContext.Current.CancellationToken);

        Assert.False(session.StoppedByScriptEnd && rows.Length == 0);
        Assert.Equal(24, rows.Length);
        Assert.All(rows, row => Assert.True(row.Length <= 80));
        Assert.Contains("[Health]", rows[0]);
        Assert.Contains(rows, row => row.Contains("Nothing needs attention."));
        Assert.Contains("Ctrl+C quits", rows[23]);
        Assert.Equal(0, exit);
        Assert.Equal(0, rig.Sessions.LiveCount);
        Assert.Equal(0, rig.Bells);
    }

    [Fact]
    public void A_serious_kodo_failure_shows_the_serious_banner_and_rings_the_bell_once()
    {
        var rig = new Rig();
        rig.Kodo.View = Rig.Failing;
        using var session = new HeadlessSession();
        var seen = new List<string[]>();
        Rig.SignInAsOwner(session)
            .Until(() => session.Rows.Length > 1 && session.Rows[1].Contains("SERIOUS"), () => seen.Add(session.Rows));
        // Two more refreshes: the failure is still failing, and the bell must not ring again.
        var reads = 0;
        session.Do(() => reads = rig.Kodo.Reads);
        rig.AdvanceUntil(session, () => rig.Kodo.Reads >= reads + 2);
        session.Do(() => seen.Add(session.Rows));

        rig.Dashboard(session).Run(TestContext.Current.CancellationToken);

        Assert.Contains("SERIOUS", seen[0][1]);
        Assert.Contains("db", seen[0][1]);
        Assert.Contains("SERIOUS", seen[1][1]);
        Assert.Equal(1, rig.Bells);
    }

    [Fact]
    public void Tab_acknowledges_the_banner_and_it_stays_away_while_the_failure_stays_serious()
    {
        var rig = new Rig();
        rig.Kodo.View = Rig.Failing;
        using var session = new HeadlessSession();
        string[] after = [];
        Rig.SignInAsOwner(session)
            .Until(() => session.Rows.Length > 1 && session.Rows[1].Contains("SERIOUS"), () => session.Application.InjectKey(Key.Tab));
        session.Until(() => !session.Rows[1].Contains("SERIOUS"), () => { });
        var reads = 0;
        session.Do(() => reads = rig.Kodo.Reads);
        rig.AdvanceUntil(session, () => rig.Kodo.Reads >= reads + 2);
        session.Do(() => after = session.Rows);

        rig.Dashboard(session).Run(TestContext.Current.CancellationToken);

        Assert.DoesNotContain("SERIOUS", after[1]);
        Assert.Equal(1, rig.Bells);
    }

    [Fact]
    public void The_screen_is_read_again_on_the_timer_without_a_key()
    {
        var rig = new Rig();
        using var session = new HeadlessSession();
        string[] rows = [];
        Rig.SignInAsOwner(session)
            .Until(() => Rig.OnScreen(session, "Nothing needs attention."), () => rig.Kodo.View = Rig.Failing);
        rig.AdvanceUntil(session, () => session.Rows.Length > 1 && session.Rows[1].Contains("SERIOUS"));
        session.Do(() => rows = session.Rows);

        rig.Dashboard(session).Run(TestContext.Current.CancellationToken);

        Assert.Contains("SERIOUS", rows[1]);
        Assert.Equal(1, rig.Bells);
        Assert.DoesNotContain(rows, row => row.Contains("Nothing needs attention."));
    }

    [Fact]
    public void A_key_reads_the_screen_again_before_the_timer()
    {
        var rig = new Rig();
        using var session = new HeadlessSession();
        var reads = 0;
        Rig.SignInAsOwner(session)
            .Until(() => Rig.OnScreen(session, "Nothing needs attention."), () => reads = rig.Kodo.Reads);
        session.Press(Key.CursorRight);
        session.Until(() => rig.Kodo.Reads > reads, () => { });

        rig.Dashboard(session).Run(TestContext.Current.CancellationToken);

        Assert.False(session.StoppedByScriptEnd && rig.Kodo.Reads <= reads);
        Assert.True(rig.Kodo.Reads > reads);
    }

    [Fact]
    public void A_revoked_session_ends_the_run_at_the_next_refresh()
    {
        var rig = new Rig();
        using var session = new HeadlessSession();
        Rig.SignInAsOwner(session)
            .Until(() => Rig.OnScreen(session, "Server: Bazaar 0.1.1"), () => rig.Sessions.RevokeAll());
        var reads = 0;
        session.Do(() => reads = rig.Kodo.Reads);
        // The run must end by itself; the idle step only keeps the script alive until it does.
        rig.AdvanceUntil(session, () => false);

        var exit = rig.Dashboard(session).Run(TestContext.Current.CancellationToken);

        Assert.Equal(1, exit);
        Assert.Equal(reads, rig.Kodo.Reads);
    }

    [Fact]
    public void Ctrl_c_ends_the_run_with_exit_code_0_and_signs_out()
    {
        var rig = new Rig();
        using var session = new HeadlessSession();
        Rig.SignInAsOwner(session)
            .Until(() => Rig.OnScreen(session, "Server: Bazaar 0.1.1"), () => session.Application.InjectKey(Key.C.WithCtrl));
        session.Until(() => false, () => { });

        var exit = rig.Dashboard(session).Run(TestContext.Current.CancellationToken);

        Assert.Equal(0, exit);
        Assert.Equal(0, rig.Sessions.LiveCount);
        Assert.Contains(rig.Audit.Entries, e => e.Kind == AdminAuditKinds.SignOut);
    }

    [Fact]
    public void An_abandoned_sign_in_ends_with_exit_code_1()
    {
        var rig = new Rig();
        using var session = new HeadlessSession();
        session.Until(() => Rig.OnScreen(session, "Sign in to the Bazaar server dashboard"), () => session.Application.InjectKey(Key.Esc));
        session.Until(() => false, () => { });

        Assert.Equal(1, rig.Dashboard(session).Run(TestContext.Current.CancellationToken));
        Assert.Empty(rig.Audit.Entries);
    }

    [Fact]
    public void A_closed_owner_gate_is_refused_and_the_sign_in_question_comes_back()
    {
        var rig = new Rig(ownerGateOpen: false);
        using var session = new HeadlessSession();
        var seen = 0;
        Rig.SignInAsOwner(session)
            .Until(() => rig.Audit.Entries.Count == 1, () => seen = rig.Audit.Entries.Count);
        session.Until(() => Rig.OnScreen(session, "Sign in to the Bazaar server dashboard"), () => session.Application.InjectKey(Key.Esc));
        session.Until(() => false, () => { });

        var exit = rig.Dashboard(session).Run(TestContext.Current.CancellationToken);

        Assert.Equal(1, exit);
        Assert.Equal(1, seen);
        Assert.Equal(AdminAuditKinds.Denied, rig.Audit.Entries[0].Kind);
    }

    [Fact]
    public void The_admin_code_door_signs_in_and_the_code_never_reaches_the_screen()
    {
        var rig = new Rig();
        using var session = new HeadlessSession();
        var screens = new List<string>();
        session.Until(() => Rig.OnScreen(session, "Sign in to the Bazaar server dashboard"), () => { });
        session.Press(Key.CursorDown, Key.Enter);
        session.Until(() => Rig.OnScreen(session, "Single-use admin code"), () => { });
        session.Capture(screens);
        session.Type(Rig.AdminCode);
        session.Capture(screens);
        session.Press(Key.Enter);
        session.Until(() => Rig.OnScreen(session, "Server: Bazaar 0.1.1"), () => { });
        session.Capture(screens);

        rig.Dashboard(session).Run(TestContext.Current.CancellationToken);

        Assert.Equal(3, screens.Count);
        Assert.All(screens, screen => Assert.DoesNotContain(Rig.AdminCode, screen));
        Assert.All(rig.Audit.Entries, e =>
        {
            Assert.DoesNotContain(Rig.AdminCode, e.Actor);
            Assert.All(e.Fields.Values, v => Assert.DoesNotContain(Rig.AdminCode, v));
        });
        Assert.Equal("admin-code", rig.Audit.Entries[0].Fields["method"]);
    }

    [Fact]
    public void An_action_key_goes_to_the_ops_actions_and_the_outcome_shows_on_the_status_line()
    {
        var rig = new Rig(withActions: true);
        using var session = new HeadlessSession();
        string[] rows = [];
        Rig.SignInAsOwner(session)
            .Until(() => Rig.OnScreen(session, "Server: Bazaar 0.1.1"), () => { });
        session.Press(new Key('/')).Type("Rebuilds");
        session.Press(Key.Enter);
        // The hint of the screen comes first; then the action key.
        session.Until(() => session.Rows[23].Contains("b: start rebuild"), () => session.Application.InjectKey(new Key('b')));
        session.Until(() => session.Rows[23].Contains("not available"), () => rows = session.Rows);

        rig.Dashboard(session).Run(TestContext.Current.CancellationToken);

        Assert.Contains("not available", rows[23]);
        Assert.DoesNotContain(rig.Audit.Entries, e => e.Kind == AdminAuditKinds.Denied);
    }

    [Fact]
    public void Without_actions_an_action_letter_does_nothing_and_opens_no_prompt()
    {
        var rig = new Rig(withActions: false);
        using var session = new HeadlessSession();
        string[] rows = [];
        Rig.SignInAsOwner(session)
            .Until(() => Rig.OnScreen(session, "Server: Bazaar 0.1.1"), () => { });
        session.Press(new Key('/')).Type("Rebuilds");
        session.Press(Key.Enter);
        session.Until(() => session.Rows[0].Length > 0 && session.Screen.Contains("Rebuilds"), () => session.Application.InjectKey(new Key('b')));
        session.Press(Key.CursorRight);
        session.Do(() => rows = session.Rows);

        rig.Dashboard(session).Run(TestContext.Current.CancellationToken);

        Assert.DoesNotContain("not available", rows[23]);
        Assert.Contains("Ctrl+C quits", rows[23]);
    }

    [Fact]
    public void The_log_filter_keys_reach_the_dashboard_on_the_logs_screen()
    {
        var rig = new Rig();
        using var session = new HeadlessSession();
        Rig.SignInAsOwner(session)
            .Until(() => Rig.OnScreen(session, "Server: Bazaar 0.1.1"), () => { });
        session.Press(Key.CursorRight, Key.CursorRight, Key.Enter);
        session.Until(() => rig.Logs.LastFilter is not null, () => { });
        var before = OpsLogLevel.Debug;
        session.Do(() => before = rig.Logs.LastFilter!.MinLevel);
        session.Type("]");
        var raised = before;
        session.Until(() => rig.Logs.LastFilter!.MinLevel != before, () => raised = rig.Logs.LastFilter!.MinLevel);

        rig.Dashboard(session).Run(TestContext.Current.CancellationToken);

        Assert.True(raised > before);
    }

    [Theory]
    [InlineData(null, 5)]
    [InlineData(0, 1)]
    [InlineData(-3, 1)]
    [InlineData(1, 1)]
    [InlineData(7, 7)]
    [InlineData(60, 60)]
    [InlineData(500, 60)]
    public void The_refresh_period_defaults_to_5_seconds_and_is_clamped_to_1_to_60(int? configured, int expected)
    {
        Assert.Equal(TimeSpan.FromSeconds(expected), new TerminalGuiDashboardOptions(configured).RefreshInterval);
    }

    [Fact]
    public void The_manifest_names_the_module()
    {
        var manifest = TuiDashboardTerminalGuiManifest.Definition;

        Assert.Equal("tui-dashboard-terminalgui", manifest.Id);
        Assert.Contains("feature:server-tui-fullscreen", manifest.Provides);
    }
}
