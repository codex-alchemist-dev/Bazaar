using Bazaar.Degradation;
using Bazaar.Server.CodingRunner;
using Bazaar.Server.CodingRunner.Handlers;
using Bazaar.Server.Git;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.RepoMap;
using Bazaar.Server.VmMounts.Abstractions;
using Bazaar.Server.VmTransport;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using HostWorkShareLayout = Bazaar.Server.CodingGit.IWorkShareLayout;

namespace Bazaar.Server.Coding.GuestHost;

/// <summary>
/// Binds the coding harness to the agent's guest VM (doc 17, "Shell and run_checks handlers" and "Guest worktree root"; doc 16, "Channel
/// directory"). It provides <see cref="IGuestWorktreeSource"/> (used by <c>shell</c>, <c>edit</c>, <c>patch</c> and <c>run_checks</c>) over the guest
/// channel directory, and <see cref="ICheckSubjectSource"/> over the host's git and the operator's check commands; and, when
/// <c>Coding:Harness:Enabled</c> is true, registers the two tools that need them (<c>shell</c>, <c>run_checks</c>), so they are offered only
/// where a guest binding exists. Everything it needs from other modules is looked up when first used; a missing one makes the port refuse every
/// call (null target, null subject), never run a command on the server host.
/// </summary>
public sealed class CodingGuestHostComponent : ICdaxModule
{
    private const string _module = "coding-guest-host";

    /// <summary>The component manifest, available without an instance.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: _module,
        Version: "0.1.0",
        Kind: ComponentKind.Adapter,
        DependsOn: [],
        // The directory is the guest transport's, the mounts are the mounts module's, the worktree directory, work-share layout and git are the
        // coding harness's host composition. All are looked up lazily.
        SoftDependsOn: ["vm-transport", "vm-mounts", "coding-runner", "coding-git", "git"],
        Provides: ["feature:coding-guest-host"],
        Description: "Binds the coding harness's guest worktree and check subject ports over the guest channel directory, the mounts and the host git.",
        Tags: ["coding", "vm", "infrastructure"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);

        // Read at registration so a malformed command stops the host start with the key named, as the other harness settings do.
        var checks = GuestCheckOptions.From(configuration);
        services.TryAddSingletonOrUnavailable<IGuestWorktreeSource>(
            _module,
            "guest-worktree",
            [typeof(IGuestChannelDirectory), typeof(ICodingWorktreeDirectory), typeof(HostWorkShareLayout), typeof(IGuestMountLayoutProvider), typeof(IScopedMountStore)],
            sp => new DirectoryGuestWorktreeSource(
                sp.GetRequiredService<IGuestChannelDirectory>(),
                sp.GetRequiredService<ICodingWorktreeDirectory>(),
                sp.GetRequiredService<HostWorkShareLayout>(),
                sp.GetRequiredService<IGuestMountLayoutProvider>(),
                sp.GetRequiredService<IScopedMountStore>()),
            part => new UnavailableGuestWorktreeSource(part));
        services.TryAddSingletonOrUnavailable<ICheckSubjectSource>(
            _module,
            "check-subject",
            [typeof(ICodingWorktreeDirectory), typeof(IGitProvider), typeof(IWorktreeFilesSource)],
            sp => new GuestCheckSubjectSource(
                sp.GetRequiredService<ICodingWorktreeDirectory>(),
                sp.GetRequiredService<IGitProvider>(),
                sp.GetRequiredService<IWorktreeFilesSource>(),
                checks),
            part => new UnavailableCheckSubjectSource(part));

        services.TryAddSingletonOrUnavailable<IRepoWorkspaceSource>(
            _module,
            "repo-workspace",
            [typeof(IGuestWorktreeSource)],
            sp => new GuestRepoWorkspaceSource(sp.GetRequiredService<IGuestWorktreeSource>()),
            part => new UnavailableRepoWorkspaceSource(part));

        if (bool.TryParse(configuration["Coding:Harness:Enabled"], out var enabled) && enabled)
        {
            services.AddBazaarCodingGuestToolHandlers();
            UnavailableCodingPorts.TryAddAll(services);
        }
    }
}

/// <summary>The guest worktree source when a service it needs is not installed: no agent holds a worktree in a guest, so every call is refused.</summary>
internal sealed class UnavailableGuestWorktreeSource(DegradedPart part) : IGuestWorktreeSource
{
    /// <summary>What is missing.</summary>
    public DegradedPart Part { get; } = part;

    /// <inheritdoc />
    public ValueTask<GuestWorktreeTarget?> ResolveAsync(string agentId, string worktreeKey, CancellationToken cancellationToken) =>
        ValueTask.FromResult<GuestWorktreeTarget?>(null);
}

/// <summary>The check subject source when a service it needs is not installed: there is nothing to check, so <c>run_checks</c> answers <c>checks_unavailable</c>.</summary>
internal sealed class UnavailableCheckSubjectSource(DegradedPart part) : ICheckSubjectSource
{
    /// <summary>What is missing.</summary>
    public DegradedPart Part { get; } = part;

    /// <inheritdoc />
    public ValueTask<Bazaar.Server.CodingRunner.CheckSubject?> ResolveAsync(string agentId, string worktreeKey, CancellationToken cancellationToken) =>
        ValueTask.FromResult<Bazaar.Server.CodingRunner.CheckSubject?>(null);
}

/// <summary>The repo workspace source when the guest worktree source is not installed: no worktree is reachable, so search and repo map are refused.</summary>
internal sealed class UnavailableRepoWorkspaceSource(DegradedPart part) : IRepoWorkspaceSource
{
    /// <summary>What is missing.</summary>
    public DegradedPart Part { get; } = part;

    /// <inheritdoc />
    public ValueTask<IRepoWorkspace?> ForWorktreeAsync(string agentId, string worktreeKey, CancellationToken cancellationToken) =>
        ValueTask.FromResult<IRepoWorkspace?>(null);
}
