using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Luau;

/// <summary>
/// The headless Luau checks as a Bazaar Component. Registers <see cref="AddBazaarLuau"/>, which includes the <c>execute_luau</c>
/// egress rule the dispatcher reads. Nothing runs until a consumer resolves the checker.
/// </summary>
public sealed class LuauComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "luau",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:luau"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddBazaarLuau();
    }
}
