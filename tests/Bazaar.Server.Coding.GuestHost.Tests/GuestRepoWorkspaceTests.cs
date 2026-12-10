using System.Diagnostics;
using System.Text.Json;
using Bazaar.Server.CodingPermissions;
using Bazaar.Server.CodingRunner;
using Bazaar.Server.CodingRunner.Handlers;
using Bazaar.Server.RepoMap;

namespace Bazaar.Server.Coding.GuestHost.Tests;

/// <summary>The worktree-keyed repo workspace (doc 17) over a real guest agent: search, file reads, and the refusals.</summary>
public sealed class GuestRepoWorkspaceTests
{
    private static CodingToolCall Call(GuestHostRig rig, string tool, string json, string? key = null) =>
        new(rig.AgentId.ToString("D"), "session-1", tool, JsonElement.Parse(json), SourceTrust: "agent", Role: ToolSessionRole.Reader, WorktreeKey: key ?? rig.Key);

    private static bool HasRipgrep()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("rg", "--version") { RedirectStandardOutput = true, UseShellExecute = false });
            p?.WaitForExit(5000);
            return p is { ExitCode: 0 };
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    [Fact]
    public async Task Search_reads_the_calling_agents_worktree_through_the_guest()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows() || !HasRipgrep(), "Needs a Unix guest agent and ripgrep.");
        await using var rig = await GuestHostRig.StartAsync();
        await File.WriteAllTextAsync(Path.Combine(rig.Worktree.Path, "notes.txt"), "alpha\nneedle-in-haystack\nomega\n");
        var handler = new SearchToolHandler(new GuestRepoWorkspaceSource(rig.Source(rig.WorkspaceMount())), new RepoToolFactory([], new CharQuarterTokenCounter()));

        var result = await handler.ExecuteAsync(Call(rig, "search", """{"pattern":"needle-in-haystack","literal":true}"""), TestContext.Current.CancellationToken);

        var json = JsonElement.Parse(result.Output);
        var match = Assert.Single(json.GetProperty("matches").EnumerateArray());
        Assert.Equal("notes.txt", match.GetProperty("path").GetString());
        Assert.Equal(2, match.GetProperty("line").GetInt32());
    }

    [Fact]
    public async Task A_key_that_names_no_worktree_is_refused_without_running_anything()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Needs a Unix guest agent.");
        await using var rig = await GuestHostRig.StartAsync();
        var handler = new SearchToolHandler(new GuestRepoWorkspaceSource(rig.Source(rig.WorkspaceMount())), new RepoToolFactory([], new CharQuarterTokenCounter()));

        var result = await handler.ExecuteAsync(Call(rig, "search", """{"pattern":"x"}""", key: "no-such-key"), TestContext.Current.CancellationToken);

        Assert.Equal("worktree_files_unavailable", JsonElement.Parse(result.Output).GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task Without_a_workspace_mount_the_source_gives_null()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Needs a Unix guest agent.");
        await using var rig = await GuestHostRig.StartAsync();
        var source = new GuestRepoWorkspaceSource(rig.Source());

        Assert.Null(await source.ForWorktreeAsync(rig.AgentId.ToString("D"), rig.Key, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ReadFile_returns_bytes_and_null_for_missing_oversize_and_escaping_paths()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Needs a Unix guest agent.");
        await using var rig = await GuestHostRig.StartAsync();
        await File.WriteAllTextAsync(Path.Combine(rig.Worktree.Path, "small.txt"), "hello");
        await File.WriteAllTextAsync(Path.Combine(rig.Worktree.Path, "big.txt"), new string('x', 500));
        var workspace = await new GuestRepoWorkspaceSource(rig.Source(rig.WorkspaceMount())).ForWorktreeAsync(rig.AgentId.ToString("D"), rig.Key, TestContext.Current.CancellationToken);
        Assert.NotNull(workspace);
        var ct = TestContext.Current.CancellationToken;

        Assert.Equal("hello", System.Text.Encoding.UTF8.GetString((await workspace.ReadFileAsync("small.txt", 100, ct))!));
        Assert.Null(await workspace.ReadFileAsync("big.txt", 100, ct));
        Assert.Null(await workspace.ReadFileAsync("missing.txt", 100, ct));
        Assert.Null(await workspace.ReadFileAsync("../outside.txt", 100, ct));
    }
}
