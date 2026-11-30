using Bazaar.Distribution;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Host.Composition;

/// <summary>
/// Every Bazaar Component this host ships (docs/design/BAZAAR-COMPONENTS.md, "Distribution manifests"). The list is data: the embedded
/// <c>distribution.json</c> names each component's assembly and type, and <see cref="DistributionLoader"/> builds them in that order. The
/// host holds no C# list of features. The service graph registers the components and the migration runner orders their SQL namespaces from
/// the same list, so the two never disagree about which components exist. A component limited to an operating system stays in the list
/// everywhere, so the graph, the migration order and the module manager still see it, and registers nothing off its system.
/// </summary>
public static class HostComponents
{
    /// <summary>The embedded resource name of this host's distribution manifest.</summary>
    public const string ManifestResource = "Bazaar.Server.Host.distribution.json";

    /// <summary>The components this host ships, in manifest order.</summary>
    public static IReadOnlyList<ICdaxModule> All { get; } = Load();

    private static List<ICdaxModule> Load()
    {
        var manifest = DistributionManifest.ReadEmbedded(typeof(HostComponents).Assembly, ManifestResource);
        return DistributionLoader.Load<ICdaxModule>(manifest)
            .Select(loaded => loaded.Applies ? loaded.Instance : new UnsupportedHereComponent(loaded.Instance))
            .ToList();
    }

    /// <summary>Keeps a component's manifest but registers none of its services, for a component whose platform is not this one.</summary>
    private sealed class UnsupportedHereComponent(ICdaxModule inner) : ICdaxModule
    {
        public ComponentManifest Manifest => inner.Manifest;

        public void AddServices(IServiceCollection services, IConfiguration configuration)
        {
        }
    }
}
