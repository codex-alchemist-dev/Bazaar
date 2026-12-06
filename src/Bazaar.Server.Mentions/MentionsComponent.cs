using Bazaar.Server.Gc.Mentions;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Mentions;

/// <summary>
/// The Mentions feature as a Bazaar Component. It holds the handle rules (<see cref="HandleSlug"/>) and the handle types only; it
/// registers no handle store (it does register the in-memory @here/@all rate counter, PROPOSED). The principal handle store is the Postgres provider <c>Bazaar.Server.Mentions.Postgres</c>, composed by the
/// host through <c>AddBazaarMentionsPostgres</c>, which registers it as <c>IAgentHandleAssigner</c> for the Agents feature.
/// </summary>
public sealed class MentionsComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "mentions",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:mentions"],
        Description: "Mentions feature with the handle rules and handle types for @mentions. The principal handle store lives in Postgres.",
        Tags: ["chat", "identity"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
        // The broadcast rate counter for @here and @all (PROPOSED, in memory). Without it agents cannot broadcast.
        services.TryAddSingleton<IBroadcastRateCounter>(sp => new InMemoryBroadcastRateCounter(sp.GetService<TimeProvider>()));
    }
}
