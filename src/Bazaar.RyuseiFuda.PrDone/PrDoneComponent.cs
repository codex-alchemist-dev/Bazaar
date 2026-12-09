using Bazaar.Server.Git;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.RyuseiFuda.PrDone;

/// <summary>
/// Moves a pull request card to Done when its pull request merges (docs/design/12, "PR cards" and "Merged-PR consumer module" [PROPOSED];
/// docs/design/21, "Merged-PR and revert facts"). It holds no tables, settings or routes: it listens to the forge's neutral PR facts and
/// calls the task service's merged-PR hook.
/// </summary>
public sealed class PrDoneComponent : ICdaxModule
{
    /// <summary>The manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "ryusei-pr-done",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["kanban"],
        Provides: ["feature:ryusei-pr-done"],
        SoftDependsOn: ["github", "git"],
        Description: "Moves the linked board card to Done when a GitHub pull request merges.",
        Tags: ["company", "git"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        services.AddBazaarPrDone();
    }
}

/// <summary>Composition of the merged-PR consumer.</summary>
public static class PrDoneServiceCollectionExtensions
{
    /// <summary>
    /// Registers the PR fact observer. The task service is resolved on first use, so the observer never creates a dependency cycle with the
    /// forge module that calls it. A mover registered first wins.
    /// </summary>
    public static IServiceCollection AddBazaarPrDone(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IMergedPrCardMover>(sp => new TaskServiceMergedPrCardMover(() => sp.GetRequiredService<Kanban.TaskService>()));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IForgePrFactObserver, PrDoneForgeFactObserver>());
        return services;
    }
}
