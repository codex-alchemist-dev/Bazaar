using Npgsql;

namespace Bazaar.EndToEnd.Tests.Harness;

/// <summary>
/// The end-to-end host with the coding harness on (docs/design/17, "End-to-end coding proof"): a throwaway repository behind the <c>sample</c> repo id, the
/// operator's check command, the model facts of the coding agent, and the process guest of doc 16 running the real guest agent for that agent. The VM
/// record and the tool grants are written here because nothing provisions them yet (GAPS.md): the provisioning wave creates VM rows, and no wire
/// command grants tools.
/// </summary>
public sealed class CodingEndToEndFixture : EndToEndFixture
{
    /// <summary>The coding agent's VM id.</summary>
    public static readonly Guid VmId = new("0e2e0000-0000-4000-8000-0000000004a1");

    private static readonly Guid _imageId = new("0e2e0000-0000-4000-8000-0000000004a2");

    /// <summary>The coding tools the agent is granted.</summary>
    public static readonly string[] Tools = LiveModel is null
        ? ["read", "patch", "shell", "run_checks", "git_commit", "git_diff", "review"]
        : ["read", "edit", "patch", "shell", "run_checks", "git_commit", "git_diff", "review"];

    /// <summary>The repository the agent works in. Null when git or sh is not available.</summary>
    public SampleRepo? Repo { get; private set; }

    /// <summary>The root of every agent's work share.</summary>
    public string WorkRoot { get; private set; } = "";

    /// <summary>True when nothing coding-related can run on this machine (no git or sh, not Linux, no unshare, or the guest agent is not built).</summary>
    public string? Unavailable { get; private set; }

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

        WorkRoot = Path.Combine(DataRoot, "work");
        Directory.CreateDirectory(WorkRoot);
    }

    protected override IEnumerable<string> ExtraKeys()
    {
        if (Repo is null)
        {
            return [];
        }

        var lane = LaneOf("coding");
        var agent = lane.AgentId.ToString("D");
        return
        [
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
            // No Coding:Harness:Models entry: the agent's model record is derived from its stored model policy, as for a hired agent (doc 17, "Model record of a hired agent").
            "--Coding:Harness:ModelCreditEmail=stub-coder@bazaar.invalid",
            "--Coding:Harness:Git:AppNoreplyEmail=bazaar-app@users.noreply.invalid",
            // No Coding:Harness:Git:AgentNames entry: the commit author name defaults to the agent's own name (doc 17).
            // Doc 17 wants exactly one Build command; the sample repo has no build, so a syntax check of its one source file stands in.
            "--Coding:Harness:Checks:Commands:0:Tool=sample-build",
            "--Coding:Harness:Checks:Commands:0:Kind=Build",
            "--Coding:Harness:Checks:Commands:0:Argv:0=sh",
            "--Coding:Harness:Checks:Commands:0:Argv:1=-n",
            "--Coding:Harness:Checks:Commands:0:Argv:2=src/add.sh",
            "--Coding:Harness:Checks:Commands:1:Tool=sample-tests",
            "--Coding:Harness:Checks:Commands:1:Kind=Test",
            "--Coding:Harness:Checks:Commands:1:Argv:0=sh",
            "--Coding:Harness:Checks:Commands:1:Argv:1=tests/test.sh",
            // The reviewer of the blind-review proof (doc 11, "Review packet"): a second agent, a member of the coding agent's chat, so its review is posted there.
            "--Coding:Review:Reviewer:AgentId=" + LaneOf("blind-reviewer").AgentId.ToString("D"),
            "--VmMounts:AgentsRoot=" + Path.Combine(DataRoot, "vm-agents"),
            "--Vms:ProcessGuest:Enabled=true",
            "--Vms:ProcessGuest:AcknowledgeNoIsolation=true",
            "--Vms:ProcessGuest:AgentCommand=" + AgentDll(),
            "--Vms:ProcessGuest:Guests:0:AgentId=" + agent,
            "--Vms:ProcessGuest:Guests:0:VmId=" + VmId.ToString("D"),
        ];
    }

    protected override async Task SeedExtraAsync(NpgsqlDataSource db, CancellationToken ct)
    {
        if (Repo is null)
        {
            return;
        }

        var lane = LaneOf("coding");
        await using var batch = db.CreateBatch();
        // Stand-in (GAPS.md): nothing provisions a VM record yet, so the harness writes the image and the VM the process guest registers its channel for.
        batch.BatchCommands.Add(new NpgsqlBatchCommand(
            "INSERT INTO golden_image (id, os, version, sha256, guest_agent_version, state) VALUES ($1, 'linux', 1, repeat('0', 64), '0.0.0', 'Ready')")
        { Parameters = { new() { Value = _imageId } } });
        batch.BatchCommands.Add(new NpgsqlBatchCommand(
            "INSERT INTO environment_vm (id, agent_id, os, parent_image_id, backend_ref, state, vcpu, memory_mb, disk_cap_gb) VALUES ($1, $2, 'linux', $3, 'process-guest-1', 'Running', 1, 512, 4)")
        { Parameters = { new() { Value = VmId }, new() { Value = lane.AgentId }, new() { Value = _imageId } } });
        var reviewer = LaneOf("blind-reviewer");
        batch.BatchCommands.Add(new NpgsqlBatchCommand("UPDATE agent SET role = 'Reviewer', name = 'Rita' WHERE agent_id = $1")
        { Parameters = { new() { Value = reviewer.AgentId } } });
        batch.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO gc_member (gc_id, principal_id, role, joined_seq) VALUES ($1, $2, 'member', 0) ON CONFLICT DO NOTHING")
        { Parameters = { new() { Value = lane.GcId }, new() { Value = reviewer.AgentId } } });
        foreach (var tool in Tools)
        {
            batch.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO agent_tool_grant (agent_id, tool, granted_by) VALUES ($1, $2, 'e2e-harness') ON CONFLICT DO NOTHING")
            { Parameters = { new() { Value = lane.AgentId }, new() { Value = tool } } });
        }

        await batch.ExecuteNonQueryAsync(ct);
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        Repo?.Dispose();
    }

    private static string AgentDll()
    {
        var host = HostProcess.HostDll(); // src/Bazaar.Server.Host/bin/<config>/net11.0/Bazaar.Server.Host.dll
        var configuration = new DirectoryInfo(Path.GetDirectoryName(host)!).Parent!.Name;
        var src = new DirectoryInfo(host).Parent!.Parent!.Parent!.Parent!.Parent!.FullName;
        var dll = Path.Combine(src, "Bazaar.Guest.Agent", "bin", configuration, "net11.0", "Bazaar.Guest.Agent.dll");
        return File.Exists(dll) ? dll : throw new FileNotFoundException("The guest agent is not built.", dll);
    }
}
