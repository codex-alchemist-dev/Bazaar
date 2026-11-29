using Cdax.Core;
using Cdax.Core.Hosting;
using Bazaar.Server.Agents.Data;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Mentions;

/// <summary>
/// The Mentions feature as a Bazaar Component. It owns the principal handle store: <see cref="PrincipalHandleRepository"/> is
/// registered as <see cref="IAgentHandleAssigner"/>, so the Agents feature sees the handle contract only. Host lists this
/// component; nothing outside this module names the concrete repository.
/// </summary>
public sealed class MentionsComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "mentions",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:mentions"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.TryAddSingleton(sp => new PrincipalHandleRepository(sp.GetRequiredService<NpgsqlDataSource>()));
        services.TryAddSingleton<IAgentHandleAssigner>(sp => sp.GetRequiredService<PrincipalHandleRepository>());
    }
}
