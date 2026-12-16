using Bazaar.RyuseiFuda.Kanban;
using Bazaar.Server.CodingRunner;
using Bazaar.Server.GcPing;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.RyuseiFuda.ForgeLines;

/// <summary>
/// Makes the forge steps of a card visible in the card's chat (docs/design/12, "Forge steps in the card's chat" [PROPOSED]; owner ruling
/// 2026-12-12: GCs are visual): the draft pull request opened, review requested when the card enters Review, and the pull request merged.
/// It holds no tables, settings or routes.
/// </summary>
public sealed class ForgeLinesComponent : ICdaxModule
{
    /// <summary>The manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "ryusei-forge-lines",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["kanban"],
        Provides: ["feature:ryusei-forge-lines"],
        SoftDependsOn: ["gc-ping", "coding-runner", "ryusei-card-links"],
        Description: "Says in the card's chat when its draft pull request opens, when review is requested, and when the pull request merges.",
        Tags: ["company", "git"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        services.TryAddSingleton<IForgeLineCards>(sp => new TaskServiceForgeLineCards(() => sp.GetRequiredService<TaskService>()));
        services.TryAddSingleton<IForgeLinePoster>(sp => new GcForgeLinePoster(() => sp.GetService<IGcPinger>()));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IDraftPrObserver, ForgeDraftPrLine>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IKanbanTransitionObserver, ForgeTransitionLines>());
    }
}
