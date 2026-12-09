using System.Text.Json;
using Bazaar.Contracts.Coding;
using Bazaar.Server.CodingPermissions;
using Bazaar.Server.CodingRunner;
using Bazaar.Server.CodingRunner.Handlers;
using Bazaar.Server.CodingStore;
using Bazaar.Server.Verification;
using Bazaar.Server.Verification.Rules;

namespace Bazaar.Server.Coding.GuestHost.Tests;

/// <summary>
/// The real <c>shell</c>, <c>patch</c> and <c>run_checks</c> handlers against a real guest agent through the new ports: the commands run as real
/// child processes of the guest agent, the patch goes over the guest wire (including a delete, which is mount-relative on the wire), and the checks
/// read the commit and changed files from a real git worktree on the host.
/// </summary>
public sealed class RealGuestToolsTests
{
    private static CodingToolCall Call(GuestHostRig rig, string tool, string json) =>
        new(rig.AgentId.ToString("D"), "session-1", tool, JsonElement.Parse(json), SourceTrust: "agent", Role: ToolSessionRole.Actor, WorktreeKey: rig.Key);

    private sealed class Rows : ICheckRunStore
    {
        public List<CheckRunRecord> Items { get; } = [];

        public ValueTask AppendAsync(CheckRunRecord record, CancellationToken cancellationToken)
        {
            Items.Add(record);
            return ValueTask.CompletedTask;
        }

        public ValueTask<CheckRunRecord?> GetAsync(Guid id, CancellationToken cancellationToken) => ValueTask.FromResult(Items.FirstOrDefault(r => r.Id == id));

        public ValueTask<IReadOnlyList<CheckRunRecord>> ListByCommitAsync(string commit, CancellationToken cancellationToken) =>
            ValueTask.FromResult<IReadOnlyList<CheckRunRecord>>([.. Items.Where(r => r.Commit == commit)]);
    }

    [Fact]
    public async Task Shell_runs_a_real_process_in_the_guest_inside_the_worktree()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The real guest agent here runs Unix commands.");
        await using var rig = await GuestHostRig.StartAsync();
        var shell = new ShellToolHandler(rig.Source(rig.WorkspaceMount()));

        var result = await shell.ExecuteAsync(Call(rig, "shell", """{"argv":["pwd"]}"""), TestContext.Current.CancellationToken);

        var json = JsonElement.Parse(result.Output);
        Assert.True(json.TryGetProperty("exit_code", out _), result.Output);
        Assert.Equal(0, json.GetProperty("exit_code").GetInt32());
        Assert.Equal(rig.Worktree.Path, json.GetProperty("stdout").GetString()!.Trim());
    }

    [Fact]
    public async Task Shell_without_a_mount_is_refused_and_runs_nothing()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The real guest agent here runs Unix commands.");
        await using var rig = await GuestHostRig.StartAsync();
        var shell = new ShellToolHandler(rig.Source());
        var marker = Path.Combine(rig.Worktree.Path, "ran");

        var result = await shell.ExecuteAsync(Call(rig, "shell", $$"""{"argv":["touch","{{marker}}"]}"""), TestContext.Current.CancellationToken);

        Assert.Equal("no_worktree", JsonElement.Parse(result.Output).GetProperty("error").GetProperty("code").GetString());
        Assert.False(File.Exists(marker));
    }

    [Fact]
    public async Task Patch_adds_updates_and_deletes_files_over_the_guest_wire()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The real guest agent here runs Unix commands.");
        await using var rig = await GuestHostRig.StartAsync();
        await File.WriteAllTextAsync(Path.Combine(rig.Worktree.Path, "old.txt"), "bye\n");
        var patch = new PatchToolHandler(rig.Source(rig.WorkspaceMount()));
        var text = "*** Begin Patch\n*** Add File: src/new.txt\n+hello\n*** Update File: README.md\n@@\n-hello\n+HELLO\n*** Delete File: old.txt\n*** End Patch";

        var result = await patch.ExecuteAsync(Call(rig, "patch", JsonSerializer.Serialize(new { patch_text = text })), TestContext.Current.CancellationToken);

        Assert.True(JsonElement.Parse(result.Output).GetProperty("applied").GetBoolean(), result.Output);
        Assert.Equal("hello\n", await File.ReadAllTextAsync(Path.Combine(rig.Worktree.Path, "src", "new.txt")));
        Assert.Equal("HELLO\n", await File.ReadAllTextAsync(Path.Combine(rig.Worktree.Path, "README.md")));
        Assert.False(File.Exists(Path.Combine(rig.Worktree.Path, "old.txt")));
    }

    [Fact]
    public async Task Run_checks_runs_the_configured_commands_in_the_guest_and_records_a_pass()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The real guest agent here runs Unix commands.");
        await using var rig = await GuestHostRig.StartAsync();
        var guests = rig.Source(rig.WorkspaceMount());
        await File.WriteAllTextAsync(Path.Combine(rig.Worktree.Path, "added.txt"), "one\n");
        var options = new GuestCheckOptions(
            [
                new CheckCommand("build", CheckToolKind.Build, ["test", "-f", "README.md"]),
                new CheckCommand("test", CheckToolKind.Test, ["echo", "Passed!  - Failed:     0, Passed:     3, Skipped:     0, Total:     3, Duration: 1 s"]),
            ],
            TimeSpan.FromSeconds(30), 50, 65_536);
        var subjects = new GuestCheckSubjectSource(rig.Worktrees, rig.Git, new WorktreeFilesSource(new Bazaar.Server.CodingGit.Fakes.FixedWorkShareLayout(rig.Share, rig.Passport)), options);
        var rows = new Rows();
        var checks = new RunChecksToolHandler(subjects, guests, rows, new ChangeRules());

        var subject = await subjects.ResolveAsync(rig.AgentId.ToString("D"), rig.Key, TestContext.Current.CancellationToken);
        var result = await checks.ExecuteAsync(Call(rig, "run_checks", "{}"), TestContext.Current.CancellationToken);

        Assert.NotNull(subject);
        Assert.Contains(subject.ChangedFiles, f => f.Path == "added.txt" && f.Kind == Bazaar.Server.Coding.Checks.ChangeKind.Added && f.NewText == "one\n");
        var row = Assert.Single(rows.Items);
        Assert.True(CheckVerdict.Pass == row.Verdict, result.Output);
        Assert.Equal(3, row.TestsPassed);
        Assert.Equal(subject.Commit, row.Commit);
        Assert.NotNull(result.Output);
    }

    [Fact]
    public async Task A_check_subject_needs_configured_commands()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The real guest agent here runs Unix commands.");
        await using var rig = await GuestHostRig.StartAsync();
        var options = new GuestCheckOptions([], TimeSpan.FromSeconds(30), 50, 65_536);
        var subjects = new GuestCheckSubjectSource(rig.Worktrees, rig.Git, new WorktreeFilesSource(new Bazaar.Server.CodingGit.Fakes.FixedWorkShareLayout(rig.Share, rig.Passport)), options);

        Assert.Null(await subjects.ResolveAsync(rig.AgentId.ToString("D"), rig.Key, TestContext.Current.CancellationToken));
    }
}
