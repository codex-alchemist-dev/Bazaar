using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.CodingEdit;

/// <summary>
/// The coding edit feature: the three edit tools, their router and metrics. Declares identity only; the host composition (Bazaar.Server.Host) registers its services.
/// </summary>
public sealed class CodingEditComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "coding-edit",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:coding-edit"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        // Intentionally empty: the host composition registers this project's services.
    }
}
