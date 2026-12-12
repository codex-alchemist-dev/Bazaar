using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.CodingReview.Sources.Postgres;

/// <summary>Postgres provider for the review's card lookup (doc 12 <c>tasks</c> and <c>task_links</c>); registers nothing without a data source.</summary>
public sealed class CodingReviewSourcesPostgresComponent : ICdaxModule
{
    /// <summary>The manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "coding-review-sources-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        SoftDependsOn: ["coding-review-sources"],
        Provides: ["coding-review-sources:provider:postgres"],
        Description: "Postgres provider that finds the board card a pull request serves, for the code review.",
        Tags: ["coding", "data", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        services.TryAddSingleton<IReviewCardLookup>(sp => new PgReviewCardLookup(sp.GetRequiredService<NpgsqlDataSource>()));
    }
}
