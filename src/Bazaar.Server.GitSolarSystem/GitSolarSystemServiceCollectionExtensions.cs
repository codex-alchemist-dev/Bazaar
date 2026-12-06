using Bazaar.Server.Constellation.Layout;
using Bazaar.Server.Constellation.Tiles;
using Bazaar.Server.Git;
using Bazaar.Server.GitSolarSystem.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.GitSolarSystem;

/// <summary>Registration of the Git Solar System module. Every registration uses TryAdd, so the host can override any of them.</summary>
public static class GitSolarSystemServiceCollectionExtensions
{
    /// <summary>
    /// Registers the feed service, the default settings and the real ports. The history source reads through
    /// <see cref="IGitHistoryReader"/> and the layout through <see cref="IConstellationOrbitLayout"/>. Without one of them the
    /// module still loads: the history source then knows no repository (the route answers 404) and the layout fails closed when used.
    /// </summary>
    public static IServiceCollection AddBazaarGitSolarSystem(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<IGitSolarSettings>(new GitSolarSettings());
        services.TryAddSingleton<IGitSolarHistorySource>(sp =>
            sp.GetService<IGitHistoryReader>() is { } reader
                ? new HistoryReaderSolarSource(reader, sp.GetRequiredService<IGitSolarSettings>())
                : new NoHistorySolarSource());
        services.TryAddSingleton<IGitSolarLayout>(sp =>
            sp.GetService<IConstellationOrbitLayout>() is { } orbit
                ? new OrbitLayoutAdapter(orbit)
                : throw new InvalidOperationException("The Git Solar System needs an IConstellationOrbitLayout; load the Constellation component."));
        services.TryAddSingleton<GitSolarFeedService>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IConstellationGraphContributor, GitGraphContributor>());
        return services;
    }
}

/// <summary>The history source of a host with no git history reader: every repository is unknown.</summary>
internal sealed class NoHistorySolarSource : IGitSolarHistorySource
{
    public Task<GitSolarHistory?> ReadAsync(string provider, string owner, string repo, CancellationToken ct) => Task.FromResult<GitSolarHistory?>(null);
}
