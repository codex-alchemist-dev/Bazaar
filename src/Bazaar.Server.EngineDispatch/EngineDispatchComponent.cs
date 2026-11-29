using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.EngineDispatch;

/// <summary>
/// The engine dispatch project as a Bazaar Component (docs/design/20). Registers the egress rules this project owns, so the host
/// lists this component next to the engine modules that contribute their own rules.
/// </summary>
public sealed class EngineDispatchComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "engine-dispatch",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:engine-dispatch"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddBazaarEngineDispatch();
    }
}
