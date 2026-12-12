using Bazaar.Degradation;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.WorkLife.Scheduler;
using Bazaar.Server.WorkLife.Scheduler.Abstractions;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.WorkLife.Postgres;

/// <summary>
/// The Work-Life Simulation's Postgres provider (docs/design/09, WP3): the durable <c>agent_schedule</c> and <c>availability</c> tables
/// behind the scheduler's ports, the availability reader the wake loop asks, the hire-time schedule and the capacity block store.
/// It replaces the scheduler's in-memory source and state store, which nothing populated.
/// </summary>
public sealed class WorkLifePostgresComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "work-life-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        SoftDependsOn: ["agent-turns"],
        Provides: ["work-life:provider:postgres"],
        Description: "Postgres provider for the Work-Life Simulation that stores agent schedules and availability.",
        Tags: ["work-life", "data", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
        var cover = new CoverOptions { Assignment = configuration[CoverOptions.SectionName + ":Assignment"] ?? "auto" };
        services.TryAddSingleton(cover);
        services.AddBazaarWorkLifePostgres();
    }
}

/// <summary>Registers the durable work-life stores.</summary>
public static class WorkLifePostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers the Postgres schedule source, availability state store, availability reader, schedule provisioner and capacity store.
    /// The source and state store replace the scheduler's refusing defaults whichever registers first; with no <c>NpgsqlDataSource</c> the stand-ins stay and health names the missing database (owner, 2026-12-06). The other stores need an <c>NpgsqlDataSource</c>.
    /// </summary>
    public static IServiceCollection AddBazaarWorkLifePostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.Replace(ServiceDescriptor.Singleton<IAgentScheduleSource>(sp =>
            sp.GetService<NpgsqlDataSource>() is not null
                ? ActivatorUtilities.CreateInstance<PgAgentScheduleSource>(sp)
                : new UnavailableAgentScheduleSource(DatabaseDegradation.Report(sp, "work-life-scheduler", "schedule-source", "Work-Life Postgres"))));
        services.Replace(ServiceDescriptor.Singleton<IAvailabilityStateStore>(sp =>
            sp.GetService<NpgsqlDataSource>() is { } dataSource
                ? new PgAvailabilityStateStore(dataSource)
                : new UnavailableAvailabilityStateStore(DatabaseDegradation.Report(sp, "work-life-scheduler", "availability-store", "Work-Life Postgres"))));
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IAgentScheduleProvisioner, PgAgentScheduleProvisioner>();
        services.TryAddSingleton<PgAgentAvailabilityReader>();
        // A module that provides IAvailabilityOverrides (the red-alert call-in) lifts a plain rest for the agents it names, and one that provides
        // IDrainWakeAllowance (the handover wrap-up) lets one wake through while an agent drains; without either the reader is the plain one.
        services.TryAddSingleton<IAgentAvailabilityReader>(sp =>
            sp.GetService<IAvailabilityOverrides>() is not null || sp.GetService<IDrainWakeAllowance>() is not null
                ? new OverrideAwareAvailabilityReader(sp.GetRequiredService<PgAgentAvailabilityReader>(), sp.GetService<IAvailabilityOverrides>(), sp.GetService<IDrainWakeAllowance>())
                : sp.GetRequiredService<PgAgentAvailabilityReader>());
        services.TryAddSingleton<IAgentCapacityStore, PgAgentCapacityStore>();
        // Without the agent store (no agent runtime on this host) there is nobody to cover: the resolver answers null.
        services.TryAddSingleton<ICoverResolver>(sp => sp.GetService<IAgentStore>() is { } agents && sp.GetService<NpgsqlDataSource>() is { } dataSource
            ? new PgCoverResolver(dataSource, agents, sp.GetRequiredService<IAgentAvailabilityReader>(), sp.GetService<IAgentDirectoryReader>(), sp.GetService<CoverOptions>())
            : NoCoverResolver.Instance);
        return services;
    }
}

/// <summary>The cover resolver of a host without an agent store or a database: nobody covers.</summary>
internal sealed class NoCoverResolver : ICoverResolver
{
    public static NoCoverResolver Instance { get; } = new();

    public ValueTask<Guid?> ResolveCoverAsync(Guid agentId, CancellationToken ct) => ValueTask.FromResult<Guid?>(null);
}
