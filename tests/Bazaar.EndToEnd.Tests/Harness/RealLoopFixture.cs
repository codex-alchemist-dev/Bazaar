using System.Globalization;
using System.Text.Json;
using Npgsql;

namespace Bazaar.EndToEnd.Tests.Harness;

/// <summary>
/// One Bazaar for the real-model loop evaluation (docs/design/34 "Live evals", docs/design/38 "Planning round", docs/design/09 shift cycle): a
/// three-agent team (an Architect and two Engineers) in one project GC, the standing planning round, dispatch, revive, the coding harness with a process
/// guest per engineer on one sample repository, and a shift window that opens about 100 seconds after seeding and lasts <see cref="WindowMinutes"/> minutes
/// (<c>BAZAAR_LOOP_MINUTES</c>, default 30), so the handover note and the daily plan happen inside the run. The tool grants are the <c>work-loop</c> bundle a
/// hire gets (stand-in: the owner-signed approval is not driven here, GAPS.md). Meant for a live model (<c>BAZAAR_E2E_LIVE_MODEL</c>); with the stub it still starts.
/// </summary>
public sealed class RealLoopFixture : EndToEndFixture
{
    /// <summary>The project GC all three agents and the owner are in.</summary>
    public static readonly Guid ProjectGcId = new("0e2e0000-0000-4000-8000-0000000006a1");

    /// <summary>The one roadmap objective.</summary>
    public const string Objective = "roadmap/objectives/fix-add.md";

    private static readonly Guid[] _vmIds = [new("0e2e0000-0000-4000-8000-0000000006b1"), new("0e2e0000-0000-4000-8000-0000000006b2")];
    private static readonly Guid _imageId = new("0e2e0000-0000-4000-8000-0000000006b0");

    // The grants of the shipped core-engineering roster (Bazaar.Server.Setup.Team TeamRosterTemplates, doc 45 1.15a): only the Architect holds kanban.create_task.
    private static readonly string[] _architectTools = ["kanban.create_task", "kanban.transition", "gc.ping", "gc.start", "kanban.hand_off", "ryusei.schedule", "ryusei.list", "ryusei.pause", "ryusei.cancel", "read", "list", "glob", "search", "repo_map", "git_diff"];
    private static readonly string[] _engineerTools = ["kanban.transition", "gc.ping", "gc.start", "kanban.hand_off", "ryusei.schedule", "ryusei.list", "ryusei.pause", "ryusei.cancel", "read", "list", "glob", "search", "repo_map", "git_diff", "edit", "patch", "run_checks", "git_commit", "git_push_draft_pr"];

    // The charters a hire would get (the roster prompts of TeamRosterTemplates), written as the Vault files a Soul binds to. Stand-in: nothing here drives the owner-signed hire.
    private static readonly string[] _charters =
    [
        "You design changes before they are built: you read the relevant design docs, name the module a change belongs in, split work into small independent tasks and state what done looks like. You do not write the code yourself.",
        "You implement one bounded change at a time in the module you are given, with tests, following the design docs exactly. You report what you built, what you ran and what failed.",
        "You write and run tests for changes others made, look for the cases the author missed, and report failures with the smallest reproduction.",
    ];

    public static readonly string[] Roles = ["Architect", "Backend Engineer", "Test Engineer"];
    public static readonly string[] Names = ["Ada", "Ben", "Cleo"];
    public static readonly string[] LaneNames = ["realloop-a", "realloop-b", "realloop-c"];

    /// <summary>Minutes the shift window lasts.</summary>
    public static int WindowMinutes { get; } = int.TryParse(Environment.GetEnvironmentVariable("BAZAAR_LOOP_MINUTES"), CultureInfo.InvariantCulture, out var m) && m > 0 ? m : 30;

    /// <summary>The folder the charters are written to (<c>Memory:Vault:RepoPath</c>).</summary>
    private string VaultDir => Path.Combine(DataRoot, "vault");

    public SampleRepo? Repo { get; private set; }

    public string WorkRoot { get; private set; } = "";

    public string? Unavailable { get; private set; }

    public DateTimeOffset ShiftStart { get; private set; }

    public DateTimeOffset ShiftEnd { get; private set; }

    protected override bool SeedsAlwaysOnShift => false;

    protected override async Task PrepareAsync(CancellationToken ct)
    {
        if (!OperatingSystem.IsLinux())
        {
            Unavailable = "The process guest needs a Linux host.";
            return;
        }

        Repo = await SampleRepo.TryCreateAsync(ct);
        if (Repo is null)
        {
            Unavailable = "git or sh is not available on this machine.";
            return;
        }

        for (var i = 0; i < 3; i++)
        {
            var dir = Path.Combine(VaultDir, "agents", LaneOf(LaneNames[i]).AgentId.ToString("D"));
            Directory.CreateDirectory(dir);
            await File.WriteAllTextAsync(Path.Combine(dir, "charter.md"), _charters[i], ct);
        }

        WorkRoot = Path.Combine(DataRoot, "work");
        Directory.CreateDirectory(WorkRoot);
    }

    protected override IEnumerable<string> ExtraKeys()
    {
        if (Repo is null)
        {
            return [];
        }

        var keys = new List<string>
        {
            "--Bazaar:WorkLifeScheduler:TickIntervalS=2",
            "--Memory:Vault:RepoPath=" + VaultDir,
            "--Memory:Vault:WriterName=Bazaar",
            "--Memory:Vault:WriterEmail=bazaar@bazaar.invalid",
            "--Memory:Vault:AuthorEmailFormat={agent}@bazaar.invalid",
            $"--Bazaar:Ryusei:ProjectId={IntakeProjectId}",
            "--Bazaar:Planning:Enabled=true",
            "--Bazaar:Planning:PassInterval=00:00:05",
            "--Bazaar:Planning:PlannerRole=Architect",
            "--Bazaar:Planning:ParticipantRoles:0=Backend Engineer",
            "--Bazaar:Planning:ParticipantRoles:1=Test Engineer",
            $"--Bazaar:Dispatch:ProjectIds:2={IntakeProjectId}",
            "--Bazaar:Dispatch:EligibleRoles:0=Backend Engineer",
            "--Bazaar:Dispatch:EligibleRoles:1=Test Engineer",
            // Revive serves the board too, with gaps a slow model can meet (the base harness compresses them to seconds).
            $"--Bazaar:Revive:ProjectIds:1={IntakeProjectId}",
            "--Bazaar:Revive:IdleGap=00:10:00",
            "--Bazaar:Revive:MaxGap=00:10:00",
            "--Bazaar:Revive:ReassignAfter=00:30:00",
            "--Coding:Harness:Enabled=true",
            "--Coding:Harness:Repo=" + TaskWorkspaceFlow.RepoId,
            "--Coding:Workspace:Root=" + WorkRoot,
            "--Coding:Workspace:DefaultBranch=main",
            "--Coding:Workspace:Repos:0:Id=" + TaskWorkspaceFlow.RepoId,
            "--Coding:Workspace:Repos:0:DefaultBranch=main",
            "--Coding:Workspace:Repos:0:ClonePath=" + Repo.MainPath,
            "--Coding:Workspace:Repos:0:Owner=owner",
            "--Coding:Workspace:Repos:0:Name=Sample",
            "--Coding:Workspace:Repos:0:InstallationId=11",
            "--Coding:Workspace:Repos:0:RepositoryId=99",
            "--Coding:Harness:Git:AppNoreplyEmail=bazaar-app@users.noreply.invalid",
            "--Coding:Harness:Checks:Commands:0:Tool=sample-build",
            "--Coding:Harness:Checks:Commands:0:Kind=Build",
            "--Coding:Harness:Checks:Commands:0:Argv:0=sh",
            "--Coding:Harness:Checks:Commands:0:Argv:1=-n",
            "--Coding:Harness:Checks:Commands:0:Argv:2=src/add.sh",
            "--Coding:Harness:Checks:Commands:1:Tool=sample-tests",
            "--Coding:Harness:Checks:Commands:1:Kind=Test",
            "--Coding:Harness:Checks:Commands:1:Argv:0=sh",
            "--Coding:Harness:Checks:Commands:1:Argv:1=tests/test.sh",
            "--VmMounts:AgentsRoot=" + Path.Combine(DataRoot, "vm-agents"),
            "--Vms:ProcessGuest:Enabled=true",
            "--Vms:ProcessGuest:AcknowledgeNoIsolation=true",
            "--Vms:ProcessGuest:AgentCommand=" + AgentDll(),
        };
        var model = LiveModel?.ModelId ?? StubModelServer.Model;
        for (var i = 1; i <= 2; i++)
        {
            var agent = LaneOf(LaneNames[i]).AgentId.ToString("D");
            keys.Add($"--Coding:Harness:Models:{agent}:ModelId={model}");
            keys.Add($"--Coding:Harness:Models:{agent}:Name={Names[i]}");
            keys.Add($"--Coding:Harness:Models:{agent}:Email={Names[i].ToLowerInvariant()}@bazaar.invalid");
            keys.Add($"--Coding:Harness:Models:{agent}:Whitelist:0={model}");
            keys.Add($"--Vms:ProcessGuest:Guests:{i - 1}:AgentId={agent}");
            keys.Add($"--Vms:ProcessGuest:Guests:{i - 1}:VmId={_vmIds[i - 1]:D}");
        }

        return keys;
    }

    protected override async Task SeedExtraAsync(NpgsqlDataSource db, CancellationToken ct)
    {
        if (Repo is null)
        {
            return;
        }

        var target = DateTimeOffset.UtcNow.AddSeconds(100);
        ShiftStart = new DateTimeOffset(target.Year, target.Month, target.Day, target.Hour, target.Minute, 0, TimeSpan.Zero).AddMinutes(1);
        ShiftEnd = ShiftStart.AddMinutes(WindowMinutes);
        var days = ShiftEnd.Date == ShiftStart.Date ? ShiftStart.ToString("ddd", CultureInfo.InvariantCulture) : "Mon-Sun";
        var shift = $"{{\"days\":\"{days}\",\"start\":\"{ShiftStart:HH:mm}\",\"end\":\"{ShiftEnd:HH:mm}\",\"tz\":\"UTC\"}}";

        await using var batch = db.CreateBatch();
        foreach (var (key, json) in new[] { ("schedule.default_shift", shift), ("schedule.default_curfew", "{}") })
        {
            batch.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO setting (key, scope, scope_id, value, updated_by) VALUES ($1, 'install', '', $2::jsonb, 'e2e-realloop') ON CONFLICT DO NOTHING")
            { Parameters = { new() { Value = key }, new() { Value = JsonSerializer.Serialize(json) } } });
        }

        // The project GC: owner and all three agents. Type project, so the objective anchor applies (doc 93 section 9).
        batch.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO gc (gc_id, type_key, title, created_by) VALUES ($1, 'project', 'Project: fix add', $2)")
        { Parameters = { new() { Value = ProjectGcId }, new() { Value = OwnerId } } });
        batch.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO gc_member (gc_id, principal_id, role, joined_seq) VALUES ($1, $2, 'member', 0)")
        { Parameters = { new() { Value = ProjectGcId }, new() { Value = OwnerId } } });
        for (var i = 0; i < 3; i++)
        {
            var lane = LaneOf(LaneNames[i]);
            batch.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO gc_member (gc_id, principal_id, role, joined_seq) VALUES ($1, $2, 'member', 0)")
            { Parameters = { new() { Value = ProjectGcId }, new() { Value = lane.AgentId } } });
            // The handle the others @-mention it by (doc 01 "Mentions"); a member without one cannot be pinged.
            batch.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO principal_handle (principal_id, principal_kind, handle) VALUES ($1, 'agent', $2) ON CONFLICT (principal_id) DO UPDATE SET handle = EXCLUDED.handle")
            { Parameters = { new() { Value = lane.AgentId }, new() { Value = Names[i].ToLowerInvariant() } } });
            batch.BatchCommands.Add(new NpgsqlBatchCommand("UPDATE agent SET name = $2, role = $3 WHERE agent_id = $1")
            { Parameters = { new() { Value = lane.AgentId }, new() { Value = Names[i] }, new() { Value = Roles[i] } } });
            var soul = Guid.NewGuid();
            batch.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO soul_versions (soul_id, version, charter_sha256, preferences, content_sha256, author, reason) VALUES ($1, 1, $2, '{}', repeat('0', 64), 'e2e-realloop', 'charter')")
            { Parameters = { new() { Value = soul }, new() { Value = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(_charters[i]))) } } });
            batch.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO soul_agent_binding (agent_id, soul_id, event, reason) VALUES ($1, $2, 'bound', 'e2e-realloop')")
            { Parameters = { new() { Value = lane.AgentId }, new() { Value = soul } } });
            foreach (var tool in i == 0 ? _architectTools : _engineerTools)
            {
                batch.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO agent_tool_grant (agent_id, tool, granted_by) VALUES ($1, $2, 'e2e-realloop') ON CONFLICT DO NOTHING")
                { Parameters = { new() { Value = lane.AgentId }, new() { Value = tool } } });
            }
        }

        // The base harness seeds one active agent per lane for the other tests; here only the team is on the payroll, so its model calls are not shared with 35 idle agents.
        batch.BatchCommands.Add(new NpgsqlBatchCommand("UPDATE agent SET state = 'retired' WHERE agent_id <> ALL ($1)")
        { Parameters = { new() { Value = LaneNames.Select(n => LaneOf(n).AgentId).ToArray() } } });
        batch.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO golden_image (id, os, version, sha256, guest_agent_version, state) VALUES ($1, 'linux', 1, repeat('0', 64), '0.0.0', 'Ready')")
        { Parameters = { new() { Value = _imageId } } });
        for (var i = 1; i <= 2; i++)
        {
            batch.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO environment_vm (id, agent_id, os, parent_image_id, backend_ref, state, vcpu, memory_mb, disk_cap_gb) VALUES ($1, $2, 'linux', $3, $4, 'Running', 1, 512, 4)")
            { Parameters = { new() { Value = _vmIds[i - 1] }, new() { Value = LaneOf(LaneNames[i]).AgentId }, new() { Value = _imageId }, new() { Value = "process-guest-" + i } } });
        }

        batch.BatchCommands.Add(new NpgsqlBatchCommand("""
            INSERT INTO vault_docs (vault_id, path, title, type, area, frontmatter) VALUES
              ($1, 'roadmap/phases/p1.md', 'Phase one', 'plan', 'roadmap', '{"kind":"phase","status":"active"}'::jsonb),
              ($1, 'roadmap/objectives/fix-add.md', 'Fix src/add.sh in the sample repo so add 2 3 prints 5, and make the checks pass', 'plan', 'roadmap', '{"kind":"objective","phase":"p1","status":"active","depends_on":[]}'::jsonb)
            ON CONFLICT DO NOTHING
            """)
        { Parameters = { new() { Value = IntakeVaultId } } });
        await batch.ExecuteNonQueryAsync(ct);
    }

    private static string AgentDll()
    {
        var host = HostProcess.HostDll();
        var configuration = new DirectoryInfo(Path.GetDirectoryName(host)!).Parent!.Name;
        var src = new DirectoryInfo(host).Parent!.Parent!.Parent!.Parent!.Parent!.FullName;
        var dll = Path.Combine(src, "Bazaar.Guest.Agent", "bin", configuration, "net11.0", "Bazaar.Guest.Agent.dll");
        return File.Exists(dll) ? dll : throw new FileNotFoundException("The guest agent is not built.", dll);
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        Repo?.Dispose();
    }
}
