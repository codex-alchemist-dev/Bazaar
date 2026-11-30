using Bazaar.Degradation;
using Bazaar.Server.CodingGit;
using Bazaar.Server.Subagents;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.CodingWorkspace;

/// <summary>Registration for the coding workspace sources.</summary>
public static class CodingWorkspaceServiceCollectionExtensions
{
    /// <summary>
    /// Registers the shipped sources with TryAdd, so an earlier registration (the VM mounts share source, the Git module's
    /// repository directory) wins: <see cref="IAgentWorkShareSource"/>, <see cref="IWorkShareLayout"/>, <see cref="ICodingRepoNameRules"/>, <see cref="ICodingRepoSource"/>
    /// and <see cref="ISubagentWorktreeAllocator"/>. <see cref="ISubagentParentWorkSource"/> is not registered: the host binds it.
    /// <see cref="CodingGitService"/> is needed (<c>AddBazaarCodingGit</c>); without it the allocator answers "unavailable" (section 4.3).
    /// </summary>
    public static IServiceCollection AddBazaarCodingWorkspace(this IServiceCollection services, Action<CodingWorkspaceOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var options = new CodingWorkspaceOptions();
        configure?.Invoke(options);
        services.TryAddSingleton(options);
        services.TryAddSingleton<IAgentWorkShareSource>(sp => new ConfiguredAgentWorkShareSource(sp.GetRequiredService<CodingWorkspaceOptions>()));
        services.TryAddSingleton<IWorkShareLayout>(sp => new WorkShareLayout(sp.GetRequiredService<IAgentWorkShareSource>()));
        services.TryAddSingleton<ICodingRepoNameRules, DefaultCodingRepoNameRules>();
        services.TryAddSingleton<ICodingRepoSource>(sp => new ConfiguredCodingRepoSource(
            sp.GetRequiredService<CodingWorkspaceOptions>(),
            sp.GetRequiredService<ICodingRepoNameRules>()));
        services.TryAddSingletonOrUnavailable<ISubagentWorktreeAllocator>(
            "coding-workspace",
            "worktrees",
            [typeof(CodingGitService), typeof(ISubagentParentWorkSource)],
            sp => new GitSubagentWorktreeAllocator(
                sp.GetRequiredService<CodingGitService>(),
                sp.GetService<IWorkShareLayout>() ?? new WorkShareLayout(sp.GetRequiredService<IAgentWorkShareSource>()),
                sp.GetRequiredService<ISubagentParentWorkSource>()),
            part => new UnavailableSubagentWorktreeAllocator(part));
        return services;
    }
}
