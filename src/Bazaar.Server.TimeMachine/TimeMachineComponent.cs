using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.TimeMachine;

/// <summary>
/// Time Machine as a Bazaar Component (docs/design/26-fun-systems.md, section 4). Registers the replay projector, the fork service
/// and the in-memory fork-link default; the Postgres stores come from <c>AddBazaarTimeMachinePostgres</c>. It depends on no component:
/// the GC read seams (<c>IGcLogReader</c>, <c>IGcReadAccess</c>) and <see cref="IForkTargetProvisioner"/> come from the GC module,
/// which is a soft dependency so it starts first when enabled.
/// </summary>
public sealed class TimeMachineComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "time-machine",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:time-machine"],
        SoftDependsOn: ["gc", "kanban", "vault"],
        Description: "Time Machine feature that replays the GC history and forks a chosen point, with Postgres stores.",
        Tags: ["company", "data"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        services.AddBazaarTimeMachine();
    }
}

/// <summary>Registration for the Time Machine module.</summary>
public static class TimeMachineRegistration
{
    /// <summary>
    /// Registers the projector, the fork service and the in-memory fork-link store (not durable). The host must register the GC read
    /// services and an <see cref="IForkTargetProvisioner"/>, and calls <c>AddBazaarTimeMachinePostgres</c> for the durable stores.
    /// Replay frame sources are optional: register them from the modules that own them, and a missing one shows as an unavailable part.
    /// </summary>
    public static IServiceCollection AddBazaarTimeMachine(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IForkLinkStore, InMemoryForkLinkStore>();
        services.TryAddSingleton<IReplayProjector>(sp => new ReplayProjector(
            sp.GetRequiredService<Bazaar.Server.Gc.Read.IGcLogReader>(),
            sp.GetRequiredService<Bazaar.Server.Gc.Read.IGcReadAccess>(),
            sp.GetService<IKanbanReplaySource>(),
            sp.GetService<IVaultReplaySource>(),
            sp.GetService<ISoulReplaySource>(),
            sp.GetService<IReputationReplaySource>()));
        services.TryAddSingleton<IReplayPointLister>(sp => new ReplayPointLister(
            sp.GetRequiredService<Bazaar.Server.Gc.Read.IGcLogReader>(),
            sp.GetRequiredService<Bazaar.Server.Gc.Read.IGcReadAccess>(),
            // A registered source wins (the Postgres audit_log reader comes from AddBazaarTimeMachinePostgres); else GC points only.
            sp.GetService<IReplayMarkerSource>()));
        services.TryAddSingleton<IForkService>(sp => new ForkService(
            sp.GetRequiredService<Bazaar.Server.Gc.Read.IGcReadAccess>(),
            sp.GetRequiredService<Bazaar.Server.Gc.Read.IGcLogReader>(),
            sp.GetRequiredService<IForkLinkStore>(),
            sp.GetRequiredService<IForkTargetProvisioner>(),
            sp.GetService<TimeProvider>()));
        return services;
    }
}
