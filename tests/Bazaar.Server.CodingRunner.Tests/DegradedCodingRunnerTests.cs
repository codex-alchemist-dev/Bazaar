using System.Text.Json;
using Bazaar.Server.CodingEdit;
using Bazaar.Server.CodingGit;
using Bazaar.Server.CodingPermissions;
using Bazaar.Server.CodingRunner.Handlers;
using Bazaar.Server.Subagents;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.CodingRunner.Tests;

/// <summary>
/// The runner without coding-permissions or coding-git (docs/design/BAZAAR-COMPONENTS.md section 4.3): it still resolves, but it
/// fails closed. No tool runs unchecked.
/// </summary>
public sealed class DegradedCodingRunnerTests
{
    [Fact]
    public void Manifest_has_no_hard_edge_and_names_both_owners_as_soft()
    {
        var manifest = CodingRunnerComponent.ManifestDefinition;

        Assert.Empty(manifest.DependsOn);
        Assert.Contains("coding-permissions", manifest.Soft);
        Assert.Contains("coding-git", manifest.Soft);
    }

    [Fact]
    public async Task Without_the_permission_gate_the_runner_denies_every_call()
    {
        using var provider = new ServiceCollection().AddBazaarCodingRunner().BuildServiceProvider();

        var runner = provider.GetRequiredService<ICodingToolRunner>();
        var result = await runner.RunAsync(
            new CodingToolCall("agent-1", "session-1", "shell", JsonElement.Parse("{}")),
            TestContext.Current.CancellationToken);

        Assert.False(result.IsOk);
        Assert.Equal(CodingToolStatus.Denied, result.Status);
        Assert.Equal("unavailable", result.ErrorCode);
        Assert.Contains("coding-runner:runner", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_coding_git_the_git_tools_answer_unavailable_and_run_nothing()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IWorktreeFilesSource>(new NoFiles());
        services.AddSingleton<ICodingToolHostContext>(new NoHost());
        services.AddBazaarCodingToolHandlers();
        using var provider = services.BuildServiceProvider();

        var handlers = provider.GetServices<ICodingToolHandler>().ToDictionary(h => h.Name, StringComparer.Ordinal);

        foreach (var name in new[] { GitDiffToolHandler.ToolName, GitCommitToolHandler.ToolName, GitPushDraftPrToolHandler.ToolName })
        {
            var handler = handlers[name];
            Assert.IsNotType<GitDiffToolHandler>(handler);
            var output = await handler.ExecuteAsync(new CodingToolCall("agent-1", "session-1", name), TestContext.Current.CancellationToken);
            Assert.Equal(1, output.Outcome.ExitCode);
            Assert.Contains("unavailable", output.Output, StringComparison.Ordinal);
            Assert.Contains("coding-runner:git", output.Output, StringComparison.Ordinal);
        }

        // The tools that need nothing from the missing module stay real.
        Assert.IsType<ReadToolHandler>(handlers[ReadToolHandler.ToolName]);
        Assert.Equal(ToolCapabilityClass.Exec, handlers[GitCommitToolHandler.ToolName].CapabilityClass);
        Assert.True(handlers[GitCommitToolHandler.ToolName].WritesWorktree);
    }

    private sealed class NoFiles : IWorktreeFilesSource
    {
        public IWorktreeFiles? FilesFor(CodingWorktree worktree) => null;
    }

    private sealed class NoHost : ICodingToolHostContext
    {
        public CodingWorktree? FindWorktree(string worktreeKey) => null;

        public ModelIdentity CommitModelFor(string agentId) => throw new NotSupportedException();

        public string ModelIdFor(string agentId) => throw new NotSupportedException();

        public ParentContext? ParentFor(CodingToolCall toolCall) => null;
    }
}
