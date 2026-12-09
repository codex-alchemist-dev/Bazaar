using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Subagents;

/// <summary>
/// Subagents as a Bazaar Component (docs/design/BAZAAR-COMPONENTS.md). The component declares the manifest only: the host still registers this feature's services itself, so this
/// adds no behaviour.
/// </summary>
public sealed class SubagentsComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "subagents",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:subagents"],
        Description: "Subagent feature that lets an agent spawn child subagents under depth and tool limits; the host registers its services.",
        Tags: ["agents"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
    }
}
