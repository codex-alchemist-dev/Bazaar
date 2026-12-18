using Bazaar.Degradation;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.CodingGit;
using Bazaar.Server.CodingPermissions;
using Bazaar.Server.CodingReview;
using Bazaar.Server.CodingRunner.Handlers;
using Bazaar.Server.RepoMap;
using Bazaar.Server.Subagents;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.CodingRunner;

/// <summary>Registration of the coding tool handlers (doc 17, WP15 follow-up: search, repo map, git, review, subagent spawn).</summary>
public static class CodingToolHandlerRegistration
{
    /// <summary>The module id, used for the degraded-part report.</summary>
    private const string _module = "coding-runner";

    /// <summary>
    /// Registers one <see cref="ICodingToolHandler"/> per tool: <c>read</c>, <c>list</c>, <c>search</c>, <c>repo_map</c>, <c>git_diff</c>,
    /// <c>git_commit</c>, <c>git_push_draft_pr</c>, <c>review</c> and <c>subagent_spawn</c>, <c>shell</c> and <c>run_checks</c>. The services they wrap, the
    /// <see cref="ICodingToolHostContext"/> and the <see cref="IWorktreeFilesSource"/> come from the host; none is defaulted, so a
    /// missing one fails resolution instead of running a tool unguarded. The edit handler is registered separately by the host.
    /// </summary>
    public static IServiceCollection AddBazaarCodingToolHandlers(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<ReadLedger>();
        services.AddSingleton<ICodingToolHandler>(sp => new ReadToolHandler(
            sp.GetRequiredService<IWorktreeFilesSource>(),
            sp.GetRequiredService<ICodingToolHostContext>(),
            sp.GetService<ReadLedger>()));
        services.AddSingleton<ICodingToolHandler>(sp => new ListToolHandler(
            sp.GetRequiredService<IWorktreeFilesSource>(),
            sp.GetRequiredService<ICodingToolHostContext>()));
        services.AddSingleton<ICodingToolHandler>(sp => new GlobToolHandler(
            sp.GetRequiredService<IWorktreeFilesSource>(),
            sp.GetRequiredService<ICodingToolHostContext>()));
        services.AddSingleton<ICodingToolHandler>(sp => KeyedRepoTools(sp)
            ? new SearchToolHandler(sp.GetRequiredService<IRepoWorkspaceSource>(), sp.GetRequiredService<IRepoToolFactory>())
            : sp.Missing(_module, "search", [typeof(ISearchTool)]) is { } searchGap
            ? new UnavailableToolHandler(SearchToolHandler.ToolName, ToolCapabilityClass.Read, writes: false, searchGap)
            : new SearchToolHandler(sp.GetRequiredService<ISearchTool>()));
        services.AddSingleton<ICodingToolHandler>(sp => KeyedRepoTools(sp)
            ? new RepoMapToolHandler(sp.GetRequiredService<IRepoWorkspaceSource>(), sp.GetRequiredService<IRepoToolFactory>())
            : sp.Missing(_module, "repo-map", [typeof(IRepoMapBuilder)]) is { } repoMapGap
            ? new UnavailableToolHandler(RepoMapToolHandler.ToolName, ToolCapabilityClass.Read, writes: false, repoMapGap)
            : new RepoMapToolHandler(sp.GetRequiredService<IRepoMapBuilder>()));
        services.AddSingleton<ICodingToolHandler>(sp => sp.Missing(_module, "git", [typeof(CodingGitService)]) is { } gitGap
            ? new UnavailableToolHandler(GitDiffToolHandler.ToolName, ToolCapabilityClass.Read, writes: false, gitGap)
            : new GitDiffToolHandler(
                sp.GetRequiredService<CodingGitService>(),
                sp.GetRequiredService<ICodingToolHostContext>()));
        services.AddSingleton<ICodingToolHandler>(sp => sp.Missing(_module, "git", [typeof(CodingGitService)]) is { } gitGap
            ? new UnavailableToolHandler(GitCommitToolHandler.ToolName, ToolCapabilityClass.Exec, writes: true, gitGap)
            : new GitCommitToolHandler(
                sp.GetRequiredService<CodingGitService>(),
                sp.GetRequiredService<ICodingToolHostContext>(),
                sp.GetServices<ICommitObserver>().ToList()));
        services.AddSingleton<ICodingToolHandler>(sp => sp.Missing(_module, "git", [typeof(CodingGitService)]) is { } gitGap
            ? new UnavailableToolHandler(GitPushDraftPrToolHandler.ToolName, ToolCapabilityClass.Post, writes: false, gitGap)
            : new GitPushDraftPrToolHandler(
                sp.GetRequiredService<CodingGitService>(),
                sp.GetRequiredService<ICodingToolHostContext>(),
                sp.GetServices<IDraftPrObserver>().ToList()));
        services.AddSingleton<ICodingToolHandler>(sp => sp.Missing(_module, "review", [typeof(ReviewService)]) is { } reviewGap
            ? new UnavailableToolHandler(ReviewToolHandler.ToolName, ToolCapabilityClass.Post, writes: false, reviewGap)
            : new ReviewToolHandler(
                sp.GetRequiredService<ReviewService>(),
                sp.GetRequiredService<ICodingToolHostContext>()));
        services.AddSingleton<ICodingToolHandler>(sp => sp.Missing(_module, "subagent", [typeof(ISubagentSpawner)]) is { } subagentGap
            ? new UnavailableToolHandler(SubagentSpawnToolHandler.ToolName, ToolCapabilityClass.Exec, writes: false, subagentGap)
            // Lazy: the spawner reaches the subagent runner, which reaches the tool dispatcher, whose bridge needs the runner that holds these
            // handlers. Resolving it on the first spawn, not while the handlers are built, breaks that cycle (found by a live host composition).
            : new SubagentSpawnToolHandler(
                new LazySubagentSpawner(() => sp.GetRequiredService<ISubagentSpawner>()),
                sp.GetRequiredService<ICodingToolHostContext>(),
                sp.GetService<IHarnessProfileSource>()));
        return services;
    }

    /// <summary>
    /// Registers the <c>shell</c> and <c>run_checks</c> handlers. They need <see cref="IGuestWorktreeSource"/>, <see cref="ICheckSubjectSource"/> and the
    /// check run store from the host, so a host calls this only once those are bound.
    /// </summary>
    public static IServiceCollection AddBazaarCodingGuestToolHandlers(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton<ICodingToolHandler>(sp => new ShellToolHandler(sp.GetRequiredService<IGuestWorktreeSource>()));
        services.AddSingleton<ICodingToolHandler>(sp => sp.Missing(_module, "run-checks", [typeof(Bazaar.Server.CodingStore.ICheckRunStore), typeof(Bazaar.Server.Verification.IChangeRules)]) is { } checksGap
            ? new UnavailableToolHandler(RunChecksToolHandler.ToolName, ToolCapabilityClass.Read, writes: true, checksGap)
            : new RunChecksToolHandler(sp.GetRequiredService<ICheckSubjectSource>(), sp.GetRequiredService<IGuestWorktreeSource>(), sp.GetRequiredService<Bazaar.Server.CodingStore.ICheckRunStore>(), sp.GetRequiredService<Bazaar.Server.Verification.IChangeRules>()));
        foreach (var offer in CodingToolDispatchExtensions.GuestOffers)
        {
            CodingToolDispatchExtensions.AddOffer(services, offer);
        }

        return services;
    }

    /// <summary>True when a host bound the worktree-keyed repo workspace (doc 17), which then wins over the single-worktree tools.</summary>
    private static bool KeyedRepoTools(IServiceProvider sp) =>
        sp.GetService(typeof(IRepoWorkspaceSource)) is not null && sp.GetService(typeof(IRepoToolFactory)) is not null;

    /// <summary>
    /// The stand-in for a tool whose service is owned by a module that is not installed. It answers "unavailable" as a failed
    /// call and runs nothing, so the model is told and the runner keeps serving the other tools.
    /// </summary>
    internal sealed class UnavailableToolHandler(string name, ToolCapabilityClass capabilityClass, bool writes, DegradedPart part) : ICodingToolHandler
    {
        /// <inheritdoc />
        public string Name => name;

        /// <inheritdoc />
        public ToolCapabilityClass CapabilityClass => capabilityClass;

        /// <inheritdoc />
        public bool WritesWorktree => writes;

        /// <inheritdoc />
        public Task<CodingToolOutput> ExecuteAsync(CodingToolCall toolCall, CancellationToken cancellationToken) =>
            Task.FromResult(new CodingToolOutput(new ExecOutcome(ExitCode: 1), $"{{\"error\":\"unavailable\",\"part\":\"{part.Name}\"}}"));
    }
}

/// <summary>An <see cref="ISubagentSpawner"/> that finds the real one on first use, so building the tool handlers does not build the spawner's dependency chain.</summary>
internal sealed class LazySubagentSpawner(Func<ISubagentSpawner> resolve) : ISubagentSpawner
{
    private readonly Lazy<ISubagentSpawner> _inner = new(resolve, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <inheritdoc />
    public Task<SubagentHandle> SpawnAsync(ParentContext parent, SubagentSpec spec, CancellationToken cancellationToken) =>
        _inner.Value.SpawnAsync(parent, spec, cancellationToken);
}
