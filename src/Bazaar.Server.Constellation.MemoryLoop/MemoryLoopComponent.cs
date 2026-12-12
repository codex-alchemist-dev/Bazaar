using Bazaar.Server.Agents.Turns.Context;
using Bazaar.Server.Constellation.Memory.Consolidation;
using Bazaar.Server.Constellation.Memory.Tools;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Presence.Sources.Abstractions;
using Bazaar.Server.Vault.Access;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Constellation.MemoryLoop;

/// <summary>
/// The memory loop (docs/design/08-memory-system.md section 7.1): the wiring that makes agent memory survive a shift. It writes an episodic note when
/// a turn ends, reads episodes for the consolidation pass, runs the pass in the rest window and posts its report in the agent's home GC, and recalls
/// recent memory into the first turn after rest. It holds no tables and no routes: the lock and the consumed marker are Constellation's Postgres
/// provider. The two sink wrappers are added by the host after every component has registered (<see cref="MemoryLoopRegistration.AddMemoryLoopSinks"/>),
/// the way the memory turn-end flush is, because wrapping needs the final sinks.
/// </summary>
public sealed class MemoryLoopComponent : ICdaxModule
{
    /// <summary>The manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "memory-loop",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        SoftDependsOn: ["constellation", "constellation-postgres", "memory-tools", "agent-turns", "presence-sources", "work-life-handover", "gc", "gateway", "memory-inbox"],
        Provides: ["feature:memory-loop"],
        Description: "Writes an episode note at every turn end, consolidates an agent's memory in its rest window, posts the report in its home GC, and recalls recent memory at shift start.",
        Tags: ["agents", "memory", "work-life"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        services.AddMemoryLoopParts(configuration);
    }
}

/// <summary>Registration of the memory loop's parts.</summary>
public static class MemoryLoopRegistration
{
    /// <summary>
    /// Registers the options, the recall gate, the job queue, the episode source, the recall context source and (when consolidation is on) the worker.
    /// The memory-bound parts exist only when <c>Memory:Vault:RepoPath</c> is set, as for the memory tools. 
    /// </summary>
    public static IServiceCollection AddMemoryLoopParts(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var options = MemoryLoopOptions.Read(configuration);
        services.TryAddSingleton(options);
        services.TryAddSingleton<ShiftRecallGate>();
        services.TryAddSingleton<MemoryLoopJobs>();
        services.TryAddSingleton(TimeProvider.System);
        if (configuration["Memory:Vault:RepoPath"] is not { Length: > 0 })
        {
            return services;
        }

        // The cursor and the lock come from the Constellation Postgres provider; without them no source is registered and the pass cannot run.
        services.TryAddSingleton<IEpisodeSource>(sp => new VaultEpisodeSource(
            sp.GetRequiredService<IMemoryVault>(),
            sp.GetRequiredService<IConsolidationCursor>(),
            sp.GetRequiredService<MemoryLoopOptions>().MaxEpisodes));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IContextSource, ShiftRecallSource>(sp => new ShiftRecallSource(
            sp.GetRequiredService<IMemoryVault>(),
            sp.GetService<IVaultAccess>() ?? new VaultPathAccess(new StaticProjectMembership(new Dictionary<string, ProjectMembers>())),
            sp.GetRequiredService<ShiftRecallGate>(),
            sp.GetRequiredService<MemoryLoopOptions>(),
            sp.GetService<ILogger<ShiftRecallSource>>())));
        if (options.ConsolidationEnabled || options.DreamingEnabled)
        {
            services.AddHostedService(sp => new MemoryLoopWorker(
                sp,
                sp.GetRequiredService<MemoryLoopJobs>(),
                sp.GetRequiredService<MemoryLoopOptions>(),
                sp.GetService<ILogger<MemoryLoopWorker>>()));
        }

        return services;
    }

    /// <summary>
    /// Wraps the registered <see cref="ITurnActivitySink"/> (so a turn's end writes its episode note) and the registered
    /// <see cref="IAvailabilityTransitionSink"/> (so a finished drain queues consolidation and a shift start arms recall). Call it once from the host
    /// after every component has registered, and before the memory turn-end flush is added, so the flush wraps this sink and commits the note.
    /// </summary>
    public static IServiceCollection AddMemoryLoopSinks(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        var options = MemoryLoopOptions.Read(configuration);
        services.TryAddSingleton(options);
        services.TryAddSingleton<ShiftRecallGate>();
        services.TryAddSingleton<MemoryLoopJobs>();
        var hasVault = configuration["Memory:Vault:RepoPath"] is { Length: > 0 };

        if (options.EpisodesEnabled && hasVault)
        {
            Wrap<ITurnActivitySink>(services, (sp, inner) => new MemoryLoopEpisodeSink(
                inner,
                () => sp.GetService<MemoryToolService>(),
                sp.GetService<TimeProvider>() ?? TimeProvider.System,
                sp.GetService<ILogger<MemoryLoopEpisodeSink>>()));
        }

        if ((options.ConsolidationEnabled || options.DreamingEnabled || options.RecallEnabled) && hasVault)
        {
            Wrap<IAvailabilityTransitionSink>(services, (sp, inner) => new MemoryLoopTransitionSink(
                inner,
                sp.GetRequiredService<MemoryLoopJobs>(),
                sp.GetRequiredService<ShiftRecallGate>(),
                sp.GetRequiredService<MemoryLoopOptions>()));
        }

        return services;
    }

    // Replaces the last registration of T with a wrapper around it. With no earlier registration the wrapper gets null.
    private static void Wrap<T>(IServiceCollection services, Func<IServiceProvider, T?, T> wrap)
        where T : class
    {
        var original = services.LastOrDefault(d => d.ServiceType == typeof(T));
        if (original is not null)
        {
            services.Remove(original);
        }

        services.AddSingleton(sp => wrap(sp, original is null ? null : Create<T>(sp, original)));
    }

    private static T Create<T>(IServiceProvider sp, ServiceDescriptor descriptor)
        where T : class =>
        descriptor.ImplementationInstance is T instance ? instance
        : descriptor.ImplementationFactory is { } factory ? (T)factory(sp)
        : (T)ActivatorUtilities.CreateInstance(sp, descriptor.ImplementationType!);
}
