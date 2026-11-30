using Cdax.Core;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.InstalledModules;

/// <summary>The manifests of every module this build ships (the same list the host composes from <c>distribution.json</c>).</summary>
public sealed record ShippedModules(IReadOnlyList<ComponentManifest> Manifests)
{
    /// <summary>Registers the shipped manifests. The host calls this with its own list, because manifests are not services.</summary>
    public static IServiceCollection AddShippedModules(IServiceCollection services, IEnumerable<ComponentManifest> manifests)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(manifests);
        services.AddSingleton(new ShippedModules([.. manifests]));
        return services;
    }
}
