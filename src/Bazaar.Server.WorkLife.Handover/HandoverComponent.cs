using Bazaar.Degradation;
using Bazaar.RyuseiFuda.Kanban.Data;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents.Turns.Context;
using Bazaar.Server.Gc.Body;
using Bazaar.Server.Gc.Create;
using Bazaar.Server.Gc.Write;
using Bazaar.Server.GcPing;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Presence.Sources.Abstractions;
using Bazaar.Server.Setup.FirstRun;
using Bazaar.Server.WorkLife;
using Bazaar.Server.WorkLife.Scheduler.Abstractions;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.WorkLife.Handover;

/// <summary>
/// Shift handover note and daily plan (docs/design/09, "Handover note and daily plan", WP5). Composes both from board and inbox facts and
/// posts them to the agent's working GC: the note when a drain ends, the plan when a shift starts. It holds no tables and no routes and
/// changes no availability state. The model-run wrap-up turn and the cover (WP6) stay parked.
/// </summary>
public sealed class HandoverComponent : ICdaxModule
{
    /// <summary>The manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "work-life-handover",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["work-life-scheduler"],
        SoftDependsOn: ["kanban", "agent-turns", "gc", "gc-ping"],
        Provides: ["feature:work-life-handover"],
        Description: "Posts a handover note when an agent's drain ends and a daily plan when its shift starts.",
        Tags: ["work-life", "agents"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        services.AddBazaarWorkLifeHandover(configuration);
    }
}

/// <summary>Composition of the handover module.</summary>
public static class HandoverServiceCollectionExtensions
{
    /// <summary>
    /// Registers the card source and the poster (degrading when another module is missing) and wraps the scheduler's drain gate and the registered transition sink. The scheduler and presence modules
    /// register first (this module depends on the scheduler, which depends on presence), so there is something to wrap.
    /// </summary>
    public static IServiceCollection AddBazaarWorkLifeHandover(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.TryAddSingleton(HandoverOptions.Read(configuration));
        // Kanban, the GC writer and the agent store belong to other modules (docs/design/BAZAAR-COMPONENTS.md section 4.3): without them the
        // module still loads, finds no card and posts nothing.
        services.TryAddSingletonOrUnavailable<IHandoverCardSource>(
            "work-life-handover",
            "card-source",
            [typeof(IKanbanTaskStore)],
            sp => new KanbanHandoverCardSource(sp.GetRequiredService<IKanbanTaskStore>()),
            _ => new NoCards());
        services.TryAddSingletonOrUnavailable<IHandoverPoster>(
            "work-life-handover",
            "gc-poster",
            [typeof(IGcLogWriter), typeof(IGcBodyCodec), typeof(IGcEnsurer), typeof(IAgentStore)],
            sp => new GcHandoverPoster(
                sp.GetRequiredService<IHandoverCardSource>(),
                sp.GetRequiredService<IGcLogWriter>(),
                sp.GetRequiredService<IGcBodyCodec>(),
                sp.GetRequiredService<IAgentStore>(),
                sp.GetRequiredService<IGcEnsurer>(),
                sp.GetRequiredService<HandoverOptions>(),
                sp.GetService<IFirstRunOwner>(),
                sp.GetService<IInboxStore>(),
                sp.GetService<ILogger<GcHandoverPoster>>(),
                () => sp.GetService<IGcPinger>()),
            _ => new NoPoster());
        // The same poster, offered to other modules as the way to say something in the home GC (doc 08 section 7.1); a stand-in posts nothing.
        services.TryAddSingleton<IAgentHomeGcPoster>(sp => sp.GetRequiredService<IHandoverPoster>() as IAgentHomeGcPoster ?? new NoHomePoster());
        services.TryAddSingleton<IAgentHomeGcPinger>(sp => sp.GetRequiredService<IHandoverPoster>() as IAgentHomeGcPinger ?? new NoHomePinger());
        services.TryAddSingleton<WrapUpRegistry>();
        services.TryAddSingleton<IDrainWakeAllowance>(sp => sp.GetRequiredService<WrapUpRegistry>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IContextSource, WrapUpContextSource>());

        Wrap<IDrainGate>(services, (sp, innerGate) => new HandoverDrainGate(
            innerGate!,
            sp.GetRequiredService<IHandoverPoster>(),
            sp.GetRequiredService<HandoverOptions>(),
            sp.GetService<TimeProvider>() ?? TimeProvider.System,
            sp.GetRequiredService<IHandoverCardSource>(),
            sp.GetRequiredService<WrapUpRegistry>(),
            sp.GetService<IInboxStore>(),
            sp.GetService<ILogger<HandoverDrainGate>>()));
        Wrap<IAvailabilityTransitionSink>(services, (sp, innerSink) => new DailyPlanTransitionSink(
            innerSink,
            sp.GetRequiredService<IHandoverPoster>(),
            sp.GetRequiredService<HandoverOptions>(),
            sp.GetService<ILogger<DailyPlanTransitionSink>>()));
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

/// <summary>Stand-in when the task store is not there: the agent has no cards.</summary>
internal sealed class NoCards : IHandoverCardSource
{
    public Task<IReadOnlyList<HandoverCard>> ListOpenAsync(Guid agentId, CancellationToken ct) => Task.FromResult<IReadOnlyList<HandoverCard>>([]);
}

/// <summary>Stand-in when the GC writer, the body codec or the agent store is not there: nothing is posted and the drain is not held up.</summary>
internal sealed class NoPoster : IHandoverPoster
{
    public Task<HandoverPostOutcome> PostNoteAsync(Guid agentId, Guid episode, DateTimeOffset at, WrapUpOutcome wrapUp, CancellationToken ct) => Task.FromResult(HandoverPostOutcome.Nothing);

    public Task<HandoverPostOutcome> PostPlanAsync(Guid agentId, DateTimeOffset at, CancellationToken ct) => Task.FromResult(HandoverPostOutcome.Nothing);
}

/// <summary>Stand-in when the home GC poster is not there: nothing is posted.</summary>
internal sealed class NoHomePoster : IAgentHomeGcPoster
{
    public Task<HomeGcPostOutcome> PostAsync(Guid agentId, string clientMessageId, string text, CancellationToken ct) => Task.FromResult(HomeGcPostOutcome.Nothing);
}

/// <summary>Stand-in when the home GC poster is not there: nothing is posted.</summary>
internal sealed class NoHomePinger : IAgentHomeGcPinger
{
    public Task<HomeGcPostOutcome> PostMentioningAsync(Guid agentId, string clientMessageId, string text, CancellationToken ct) => Task.FromResult(HomeGcPostOutcome.Nothing);
}
