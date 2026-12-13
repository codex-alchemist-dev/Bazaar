using Bazaar.RyuseiFuda.Kanban;
using Bazaar.Server.GcPing;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Bazaar.RyuseiFuda.AssignLine;

/// <summary>
/// Makes every card assignment visible in the card's chat (docs/design/12, "Visible assignment line" [PROPOSED]; docs/design/06, "Visible pings").
/// It holds no table, no tool and no setting: a hidden wake is not allowed, so the line is the rule, not an option.
/// </summary>
public sealed class AssignLineComponent : ICdaxModule
{
    /// <summary>The manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "ryusei-assign-line",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["kanban"],
        Provides: ["feature:ryusei-assign-line"],
        SoftDependsOn: ["gc-ping"],
        Description: "Posts one visible line in the card's chat, pinging the agent, whenever a card is assigned or an owner is asked to resume.",
        Tags: ["company"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        services.TryAddSingleton<IAssignAnnouncer>(sp => new GcAssignAnnouncer(() => sp.GetService<IGcPinger>(), sp.GetRequiredService<ILogger<GcAssignAnnouncer>>()));
    }
}
