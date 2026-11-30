using Bazaar.Server.Agents.Data;
using Bazaar.Server.Gateway.Pipeline;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Presence.Sources.Abstractions;
using Bazaar.Server.WorkLife.Scheduler.Abstractions;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.WorkLife.Scheduler;

/// <summary>
/// The shift scheduler as a Bazaar Component (docs/design/09, "Schedule calculator" and "Availability machine"). It drives each agent's
/// availability from its schedule and reports every applied transition to presence through the presence sources module. The source,
/// the state store and the drain gate are in memory or immediate until the durable ones (doc 09 WP3, WP5) register theirs first.
/// </summary>
public sealed class WorkLifeSchedulerComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "work-life-scheduler",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["presence-sources"],
        SoftDependsOn: ["agent-turns"],
        Provides: ["feature:work-life-scheduler"],
        Description: "Shift scheduler that moves each agent between availability states from its schedule and reports them to presence.",
        Tags: ["work-life", "agents"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        services.AddBazaarWorkLifeScheduler(configuration);
    }
}

/// <summary>Registers the shift scheduler.</summary>
public static class WorkLifeSchedulerServiceCollectionExtensions
{
    /// <summary>Adds the scheduler, its in-memory defaults and the hosted loop. Options bind from <c>Bazaar:WorkLifeScheduler</c>.</summary>
    public static IServiceCollection AddBazaarWorkLifeScheduler(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.TryAddSingleton(ShiftSchedulerOptionsReader.Read(configuration.GetSection(ShiftSchedulerOptions.SectionName)));
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<InMemoryAgentScheduleSource>();
        services.TryAddSingleton<IAgentScheduleSource>(sp => sp.GetRequiredService<InMemoryAgentScheduleSource>());
        services.TryAddSingleton<IAvailabilityStateStore, InMemoryAvailabilityStateStore>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISettingContribution, WorkLifeSettingContribution>());
        // A host that runs agent turns has a lease store: a shift that ends mid-turn waits for the turn. Without one, drain is immediate.
        services.TryAddSingleton<IDrainGate>(sp => sp.GetService<ILeaseStore>() is { } leases
            ? new LeaseDrainGate(leases, sp.GetRequiredService<TimeProvider>())
            : new ImmediateDrainGate());
        services.TryAddSingleton<CapacityFeed>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IGatewayEventSink, QuotaCapacityGatewayEventSink>());
        services.AddHostedService<AgentRestingService>();
        services.TryAddSingleton(sp => new ShiftScheduler(
            sp.GetRequiredService<IAgentScheduleSource>(),
            sp.GetRequiredService<IAvailabilityStateStore>(),
            sp.GetRequiredService<IDrainGate>(),
            sp.GetRequiredService<ShiftSchedulerOptions>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetService<IAvailabilityTransitionSink>(),
            sp.GetService<ILogger<ShiftScheduler>>()));
        services.AddHostedService<ShiftSchedulerHostedService>();
        return services;
    }
}
