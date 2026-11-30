using Bazaar.Search;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Search.PgFts;

/// <summary>
/// The Postgres full-text search provider as a Cdax module (docs/design/03, "Provider modules"). Needs the host's shared
/// <see cref="NpgsqlDataSource"/>. Multiple search providers may register; the Search module picks the first usable one.
/// </summary>
public sealed class PgFtsSearchComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "search.pgfts",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["search"],
        Provides: ["provider:search.pgfts"],
        Description: "Postgres full-text search provider. The Search feature uses the first usable search provider it finds.",
        Tags: ["search", "data", "provider"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddSingleton<ISearchProvider>(sp => new PgFtsSearchProvider(sp.GetRequiredService<NpgsqlDataSource>()));
    }
}
