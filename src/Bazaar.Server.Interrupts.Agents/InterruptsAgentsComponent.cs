using Bazaar.Degradation;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Gc.Write;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Interrupts.Agents;

/// <summary>
/// Wires the interrupt stack into the agent turn loop (doc 24 section 3, doc 06 "Concurrency and recovery"): the gate the runner polls at tool
/// boundaries, the sweep that resumes suspended turns, and the GC lines for push, pop and refused pushes. It needs the interrupt store
/// (<c>IInterruptStackService</c>, <c>IInterruptResumeStore</c>) and the turn runner; without them the gate is absent, the part shows as degraded,
/// and turns never suspend. There is no in-memory fallback: a missing store means no interrupt reaches a running turn.
/// </summary>
public sealed class InterruptsAgentsComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "interrupts-agents",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        SoftDependsOn: ["interrupts", "agent-turns", "gc"],
        Provides: ["feature:interrupt-turn-gate"],
        Description: "Suspends a running turn at a tool boundary when an interrupt frame is pushed, and resumes it when the frame pops.",
        Tags: ["company", "safety", "agents", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        services.TryAddSingleton(InterruptAgentsOptions.From(configuration));

        Type[] needs = [typeof(IInterruptStackService), typeof(IInterruptResumeStore), typeof(ITurnResumer), typeof(ITurnStore)];
        services.TryAddSingletonOrNull<InterruptTurnGate>(
            "interrupts-agents",
            "turn-gate",
            needs,
            sp => new InterruptTurnGate(
                sp.GetRequiredService<IInterruptStackService>(),
                sp.GetRequiredService<IInterruptResumeStore>(),
                // Deferred: the runner is the resumer and itself holds this gate, so resolving it here would be a cycle.
                () => sp.GetRequiredService<ITurnResumer>(),
                sp.GetRequiredService<ITurnStore>(),
                sp.GetService<ILogger<InterruptTurnGate>>()));
        // The runner resolves ITurnInterruptGate as an optional service; it is null while the gate's needs are missing.
        services.TryAddSingleton<ITurnInterruptGate>(sp => sp.GetService<InterruptTurnGate>()!);
        services.AddHostedServiceOrIdle(
            "interrupts-agents",
            "resume-sweep",
            needs,
            sp => new InterruptResumeSweeper(
                sp.GetRequiredService<InterruptTurnGate>(), sp.GetRequiredService<InterruptAgentsOptions>(), sp.GetService<ILogger<InterruptResumeSweeper>>()));

        // Added once: a second AddServices call leaves the first registration (a factory cannot be told apart by TryAddEnumerable).
        if (services.Any(d => d.ServiceType == typeof(InterruptGcAnnouncer)))
            return;

        // The GC lines are an observer of the stack store; the announcer is absent without a GC writer, and the observer then does nothing.
        services.TryAddSingletonOrNull<InterruptGcAnnouncer>(
            "interrupts-agents",
            "gc-lines",
            [typeof(IGcLogWriter)],
            sp => new InterruptGcAnnouncer(sp.GetRequiredService<IGcLogWriter>(), sp.GetService<TimeProvider>()));
        services.AddSingleton<IInterruptStackObserver>(sp => (IInterruptStackObserver?)sp.GetService<InterruptGcAnnouncer>() ?? NoopObserver.Instance);
    }

    private sealed class NoopObserver : IInterruptStackObserver
    {
        public static readonly NoopObserver Instance = new();

        public Task OnPushedAsync(InterruptFrame frame, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task OnPushRefusedAsync(Guid agentId, InterruptSource source, Guid gcId, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task OnPoppedAsync(InterruptFrame popped, InterruptFrame? resumed, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
