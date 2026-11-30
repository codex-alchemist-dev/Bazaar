using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Search;

/// <summary>
/// The neutral Search feature. Registers <see cref="ISearchService"/> over whatever <see cref="ISearchProvider"/> modules the
/// host composes (for example <c>Bazaar.Search.PgFts</c>). It registers no provider itself.
/// </summary>
public sealed class SearchComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "search",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:search"],
        Description: "Neutral search feature. Offers one search service over whichever search providers the host composes.",
        Tags: ["search", "platform"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
        services.TryAddSingleton<ISearchService, SearchService>();
    }
}
