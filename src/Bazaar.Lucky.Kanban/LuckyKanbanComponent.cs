using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Lucky.Kanban;

/// <summary>
/// The Kanban bridge for I'm Feeling Lucky (docs/design/26-fun-systems.md, section 6). It binds <see cref="ILuckyCardWriter"/> to the
/// Kanban task service. Optional: without it, an owner's mark makes no card and the rest of a run still applies.
/// </summary>
public sealed class LuckyKanbanComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "lucky-kanban",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["lucky"],
        SoftDependsOn: ["kanban"],
        Provides: ["feature:lucky-kanban"],
        Description: "Creates Kanban cards for Lucky ideas when the board is installed; Lucky runs without it.",
        Tags: ["lucky", "kanban", "bridge"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        services.AddBazaarLuckyKanban();
    }
}
