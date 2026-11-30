using Bazaar.Degradation;
using Bazaar.Server.CodingWorkspace;
using Bazaar.Server.Git;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.CodingGit.GitHub;

/// <summary>
/// Maps the coding workspace module's repository source onto the host's <see cref="ICodingRepoDirectory"/> (doc 17, "Workspace
/// sources"). A null source result stays null, which refuses the call.
/// </summary>
/// <param name="source">Where the repositories come from.</param>
public sealed class CodingRepoDirectoryAdapter(ICodingRepoSource source) : ICodingRepoDirectory
{
    private readonly ICodingRepoSource _source = source ?? throw new ArgumentNullException(nameof(source));

    /// <inheritdoc />
    public async ValueTask<CodingRepoBinding?> FindAsync(string repoId, CancellationToken cancellationToken)
    {
        var record = await _source.FindAsync(repoId, cancellationToken).ConfigureAwait(false);
        return record is null
            ? null
            : new CodingRepoBinding(record.ClonePath, record.InstallationId, record.Owner, record.Name, record.RepositoryId);
    }
}

/// <summary>
/// The repository source and directory when the workspace module is not installed. It knows no repository: a null result refuses the
/// call, so no git operation runs against an unknown repository.
/// </summary>
internal sealed class NoCodingRepoSource : ICodingRepoSource, ICodingRepoDirectory
{
    internal static NoCodingRepoSource Instance { get; } = new();

    /// <inheritdoc />
    ValueTask<CodingRepoRecord?> ICodingRepoSource.FindAsync(string repoId, CancellationToken cancellationToken) =>
        ValueTask.FromResult<CodingRepoRecord?>(null);

    /// <inheritdoc />
    ValueTask<CodingRepoBinding?> ICodingRepoDirectory.FindAsync(string repoId, CancellationToken cancellationToken) =>
        ValueTask.FromResult<CodingRepoBinding?>(null);
}

/// <summary>Registers the coding workspace sources for the harness (doc 17, "Workspace sources").</summary>
public static class CodingWorkspaceHostExtensions
{
    /// <summary>
    /// When <c>Coding:Harness:Enabled</c> is true, registers the work-share layout, the repository source, the
    /// <see cref="ICodingRepoDirectory"/> adapter and the subagent worktree allocator, all with TryAdd so a host registration made
    /// first wins. Settings come from <c>Coding:Workspace:Root</c>, <c>Coding:Workspace:Repos</c> (used only when no
    /// <see cref="IGitRepositoryDirectory"/> is registered) and <c>Coding:Workspace:DefaultBranch</c> (for the Git directory's repos; default main). The host must still bind
    /// <see cref="ISubagentParentWorkSource"/>; until it does, the allocator fails when first resolved and no worktree is handed out.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configuration">Host configuration. Null means off.</param>
    public static IServiceCollection AddBazaarCodingWorkspaceSources(this IServiceCollection services, IConfiguration? configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (!bool.TryParse(configuration?["Coding:Harness:Enabled"], out var enabled) || !enabled)
        {
            return services;
        }

        // Chosen at resolution time so module registration order does not matter: the Git module's directory when it is
        // registered, else the operator's Coding:Workspace:Repos list. TryAdd, so a host registration made first still wins.
        var defaultBranch = configuration!["Coding:Workspace:DefaultBranch"] ?? "main";
        services.TryAddSingletonOrUnavailable<ICodingRepoSource>(
            "coding-git-github",
            "repo-source",
            [typeof(CodingWorkspaceOptions), typeof(ICodingRepoNameRules)],
            sp => sp.GetService<IGitRepositoryDirectory>() is { } directory
                ? new GitDirectoryCodingRepoSource(directory, sp.GetRequiredService<CodingWorkspaceOptions>(), defaultBranch)
                : new ConfiguredCodingRepoSource(sp.GetRequiredService<CodingWorkspaceOptions>(), sp.GetRequiredService<ICodingRepoNameRules>()),
            _ => NoCodingRepoSource.Instance);
        services.AddBazaarCodingWorkspace(options =>
        {
            options.Root = configuration!["Coding:Workspace:Root"];
            foreach (var section in configuration.GetSection("Coding:Workspace:Repos").GetChildren())
            {
                options.Repos.Add(new CodingRepoOptions
                {
                    Id = section["Id"],
                    DefaultBranch = section["DefaultBranch"] ?? "main",
                    ClonePath = section["ClonePath"],
                    InstallationId = long.TryParse(section["InstallationId"], out var installation) ? installation : 0,
                    Owner = section["Owner"],
                    Name = section["Name"],
                    RepositoryId = long.TryParse(section["RepositoryId"], out var repositoryId) ? repositoryId : 0,
                });
            }
        });
        services.TryAddSingletonOrUnavailable<ICodingRepoDirectory>(
            "coding-git-github",
            "repo-directory-adapter",
            [typeof(ICodingRepoSource)],
            sp => new CodingRepoDirectoryAdapter(sp.GetRequiredService<ICodingRepoSource>()),
            _ => NoCodingRepoSource.Instance);
        return services;
    }
}
