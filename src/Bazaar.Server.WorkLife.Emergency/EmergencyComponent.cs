using Bazaar.Server.Agents.Data;
using Bazaar.Server.GcPing;
using Bazaar.Server.Interrupts;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.WorkLife.Scheduler.Abstractions;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.WorkLife.Emergency;

/// <summary>
/// The owner emergency bypass (docs/design/09, "Emergency override", WP10; docs/design/24 section 3, DECIDED C35). It listens to the interrupt
/// stack and, for an owner interrupt tagged <c>emergency</c>, calls the agent in even on vacation. No table, no route, no tool.
/// </summary>
public sealed class EmergencyComponent : ICdaxModule
{
    /// <summary>The manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "work-life-emergency",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["work-life-scheduler"],
        SoftDependsOn: ["interrupts", "interrupts-postgres", "gc-ping", "agent-turns"],
        Provides: ["feature:work-life-emergency"],
        Description: "Brings an agent on shift, even from vacation, when the owner pushes an interrupt tagged emergency, and says so in the chat.",
        Tags: ["work-life", "safety"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);

        // Added whether or not the other modules are present: the observer is built only when the interrupt stack asks for its observers,
        // and a host without the ports gets the no-op instead of a failed start.
        services.AddSingleton<IInterruptStackObserver>(sp =>
            sp.GetService<IEmergencyBypass>() is { } bypass && sp.GetService<IGcPinger>() is { } pinger && sp.GetService<IAgentStore>() is { } agents
                ? new EmergencyBypassObserver(
                    bypass,
                    pinger,
                    async (id, ct) => (await agents.GetListingAsync(id, ct).ConfigureAwait(false))?.Name,
                    sp.GetService<ISettingStore>(),
                    sp.GetService<IAuditLog>(),
                    sp.GetService<TimeProvider>(),
                    sp.GetService<ILogger<EmergencyBypassObserver>>())
                : NoEmergencyObserver.Instance);
    }
}

internal sealed class NoEmergencyObserver : IInterruptStackObserver
{
    public static NoEmergencyObserver Instance { get; } = new();

    public Task OnPushedAsync(InterruptFrame frame, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task OnPushRefusedAsync(Guid agentId, InterruptSource source, Guid gcId, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task OnPoppedAsync(InterruptFrame popped, InterruptFrame? resumed, CancellationToken cancellationToken = default) => Task.CompletedTask;
}
