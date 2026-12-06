using Bazaar.Contracts.Gc;
using Bazaar.Degradation;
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
        SoftDependsOn: ["gc", "kanban", "vault", "degradation"],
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
        // No database, no fork links: the stand-in refuses a fork before anything is provisioned, and health names the missing database
        // until the Postgres provider replaces it (owner, 2026-12-06). InMemoryForkLinkStore is a test fake only.
        services.TryAddSingleton<IForkLinkStore>(sp => new UnavailableForkLinkStore(
            DatabaseDegradation.Report(sp, "time-machine", "fork-links", "Time Machine Postgres")));

        // The GC read seams come from the gc module (soft dependency). Without them each part answers "unavailable" and the module
        // still starts (docs/design/BAZAAR-COMPONENTS.md section 4.3).
        Type[] gcReads = [typeof(Bazaar.Server.Gc.Read.IGcLogReader), typeof(Bazaar.Server.Gc.Read.IGcReadAccess)];
        services.TryAddSingletonOrUnavailable<IReplayProjector>(
            "time-machine",
            "replay",
            gcReads,
            sp => new ReplayProjector(
                sp.GetRequiredService<Bazaar.Server.Gc.Read.IGcLogReader>(),
                sp.GetRequiredService<Bazaar.Server.Gc.Read.IGcReadAccess>(),
                sp.GetService<IKanbanReplaySource>(),
                sp.GetService<IVaultReplaySource>(),
                sp.GetService<ISoulReplaySource>(),
                sp.GetService<IReputationReplaySource>()),
            part => new UnavailableTimeMachine(part));
        services.TryAddSingletonOrUnavailable<IReplayPointLister>(
            "time-machine",
            "replay-points",
            gcReads,
            sp => new ReplayPointLister(
                sp.GetRequiredService<Bazaar.Server.Gc.Read.IGcLogReader>(),
                sp.GetRequiredService<Bazaar.Server.Gc.Read.IGcReadAccess>(),
                // A registered source wins (the Postgres audit_log reader comes from AddBazaarTimeMachinePostgres); else GC points only.
                sp.GetService<IReplayMarkerSource>()),
            part => new UnavailableTimeMachine(part));
        services.TryAddSingletonOrUnavailable<IForkService>(
            "time-machine",
            "fork",
            [.. gcReads, typeof(IForkTargetProvisioner)],
            sp => new ForkService(
                sp.GetRequiredService<Bazaar.Server.Gc.Read.IGcReadAccess>(),
                sp.GetRequiredService<Bazaar.Server.Gc.Read.IGcLogReader>(),
                sp.GetRequiredService<IForkLinkStore>(),
                sp.GetRequiredService<IForkTargetProvisioner>(),
                sp.GetService<TimeProvider>()),
            part => new UnavailableTimeMachine(part));
        return services;
    }
}

/// <summary>The stand-in for the replay, replay points and fork parts while the GC read services are missing. Every call fails with <see cref="PartUnavailableException"/>.</summary>
internal sealed class UnavailableTimeMachine(DegradedPart part) : IReplayProjector, IReplayPointLister, IForkService
{
    public Task<ReplayFrame> ProjectAsync(ReplayCursor cursor, GcPrincipal viewer, CancellationToken ct) =>
        Task.FromException<ReplayFrame>(new PartUnavailableException(part));

    public Task<ReplayPointPage> ListAsync(Guid gcId, long afterSeq, int limit, TimeSpan? bucket, GcPrincipal viewer, CancellationToken ct) =>
        Task.FromException<ReplayPointPage>(new PartUnavailableException(part));

    public Task<ForkResult> ForkAsync(ForkRequest request, CancellationToken ct) =>
        Task.FromException<ForkResult>(new PartUnavailableException(part));
}
