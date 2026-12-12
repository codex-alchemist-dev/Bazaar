using Bazaar.Client.Tui;
using Bazaar.Client.Tui.Dashboard;
using Bazaar.Client.Tui.Dashboard.TerminalGui;
using Bazaar.Client.Tui.Host;
using Bazaar.Client.Tui.TerminalGui.Tests;
using System.Security.Cryptography;
using System.Text;
using Bazaar.EndToEnd.Tests.Harness;
using Bazaar.Roles.Abstractions;
using Bazaar.Roles.Postgres;
using Bazaar.Server.WebAdmin;
using Npgsql;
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

/// <summary>Answers every confirmation with yes and refuses any other question: an action that asks for more than a confirmation is a failure.</summary>
internal sealed class YesWidgets : IPromptWidgets
{
    public string? TextEntry(string prompt, string? defaultValue) => throw new InvalidOperationException(prompt);

    public string? SecretEntry(string prompt) => throw new InvalidOperationException(prompt);

    public string? PickOne(string prompt, IReadOnlyList<string> options, string? defaultOption) => throw new InvalidOperationException(prompt);

    public IReadOnlyList<string>? PickMany(string prompt, IReadOnlyList<string> options, IReadOnlyList<string> defaults) => throw new InvalidOperationException(prompt);

    public bool? YesNo(string prompt, bool defaultYes) => true;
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

    private async Task<long> AuditCountAsync(string kind, string actor, CancellationToken ct)
    {
        await using var command = env.Db.CreateCommand("SELECT count(*) FROM audit_log WHERE kind = $1 AND actor = $2");
        command.Parameters.AddWithValue(kind);
        command.Parameters.AddWithValue(actor);
        return (long)(await command.ExecuteScalarAsync(ct))!;
    }

    [Fact]
    public async Task An_owner_action_is_audited_and_a_non_owner_with_only_the_members_capability_is_refused_and_the_refusal_audited()
    {
        env.RequireRunning();
        var ct = TestContext.Current.CancellationToken;
        await using var wiring = await new ServerTuiWiring().OpenOpsAsync(Variables(), ct) ?? throw new InvalidOperationException("The TUI could not open the database.");
        var actions = wiring.ActionsFor(new YesWidgets()) ?? throw new InvalidOperationException("The write actions are not wired: no audit writer.");
        Assert.NotNull(wiring.Permissions);

        // The owner on the box starts a rebuild: not refused, and the audit chain has the entry under the owner's id.
        var owner = await wiring.SignIn.SignInOwnerAsync(ct) ?? throw new InvalidOperationException("The owner's local gate is closed.");
        var ownerId = owner.Identity.PrincipalId.ToString("D");
        var started = await actions.StartRebuildAsync(owner, ct);
        Assert.NotEqual(OpsActionStatus.Forbidden, started.Status);
        Assert.NotEqual(OpsActionStatus.SessionEnded, started.Status);
        Assert.True(await AuditCountAsync(AdminAuditKinds.RebuildStart, ownerId, ct) >= 1, "no rebuild audit entry for the owner: " + started.Message);

        // A second person holds one role that grants only admin.members, so the admin-code door lets them in (some admin right) but not to rebuild.
        var other = Guid.CreateVersion7();
        var roleId = Guid.CreateVersion7();
        await using (var human = env.Db.CreateCommand("INSERT INTO human (id, display_name, role, status) VALUES ($1, 'Members admin', 'coworker', 'active')"))
        {
            human.Parameters.AddWithValue(other);
            await human.ExecuteNonQueryAsync(ct);
        }

        var roles = new PostgresRoleStore(env.Db);
        var now = DateTimeOffset.UtcNow;
        Assert.True(await roles.CreateAsync(new Role(roleId, "tui-members-only", "test", null, false, [new Grant(Capabilities.AdminMembers, Scope.Instance)], now, now), ct));
        Assert.True(await roles.AssignAsync(new RoleAssignment(other, PrincipalKind.Human, roleId, owner.Identity.PrincipalId, now), ct));

        const string code = "TUI-E2E-ADMIN-CODE-0001";
        await using (var insert = env.Db.CreateCommand(
            "INSERT INTO handoff_code (code_hash, principal_id, principal_kind, device_id, audience, created_at, expires_at) VALUES ($1, $2, 'Human', $3, 'admin', now(), now() + interval '60 seconds')"))
        {
            insert.Parameters.AddWithValue(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(code))));
            insert.Parameters.AddWithValue(other);
            insert.Parameters.AddWithValue(Guid.CreateVersion7());
            await insert.ExecuteNonQueryAsync(ct);
        }

        var admin = await wiring.SignIn.SignInWithCodeAsync(code, ct) ?? throw new InvalidOperationException("The admin code was refused.");
        var refused = await actions.StartRebuildAsync(admin, ct);

        Assert.Equal(OpsActionStatus.Forbidden, refused.Status);
        Assert.True(await AuditCountAsync(AdminAuditKinds.Denied, other.ToString("D"), ct) >= 1, "the refusal was not audited");
        Assert.Equal(0, await AuditCountAsync(AdminAuditKinds.RebuildStart, other.ToString("D"), ct));

        // A person with no admin right at all gets no session from the same door.
        var nobody = Guid.CreateVersion7();
        await using (var human = env.Db.CreateCommand("INSERT INTO human (id, display_name, role, status) VALUES ($1, 'No rights', 'coworker', 'active')"))
        {
            human.Parameters.AddWithValue(nobody);
            await human.ExecuteNonQueryAsync(ct);
        }

        const string code2 = "TUI-E2E-ADMIN-CODE-0002";
        await using (var insert = env.Db.CreateCommand(
            "INSERT INTO handoff_code (code_hash, principal_id, principal_kind, device_id, audience, created_at, expires_at) VALUES ($1, $2, 'Human', $3, 'admin', now(), now() + interval '60 seconds')"))
        {
            insert.Parameters.AddWithValue(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(code2))));
            insert.Parameters.AddWithValue(nobody);
            insert.Parameters.AddWithValue(Guid.CreateVersion7());
            await insert.ExecuteNonQueryAsync(ct);
        }

        Assert.Null(await wiring.SignIn.SignInWithCodeAsync(code2, ct));
    }
}
