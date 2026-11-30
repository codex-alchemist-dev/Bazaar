using Bazaar.Degradation;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Gc.Body;
using Bazaar.Server.Health;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Presence.Abstractions;
using Bazaar.Server.Security.Taint;
using Bazaar.Server.Setup.FirstRun;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Interrupts;

/// <summary>
/// The Interrupt System module (docs/design/24 section 3). Registers the reason cipher and the system producer. The stack store
/// (<c>IInterruptStackService</c> and <c>IInterruptStackReader</c>) is the Postgres provider's, registered by
/// <c>AddBazaarInterruptsPostgres</c>. Reasons are sealed through the GC body codec and system pushes resolve the company owner,
/// so the component needs <c>gc</c> and <c>setup</c>. The <c>interrupt_frame</c> migrations ship with the server's own SQL. Host composition maps
/// <c>POST /company/interrupts</c> with <see cref="InterruptsReadRoute.MapCompanyInterrupts"/>.
/// </summary>
public sealed class InterruptsComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "interrupts",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["gc", "setup"],
        SoftDependsOn: ["agent-turns", "presence"],
        Provides: ["feature:interrupt-stack"],
        // The inbox store (IInboxStore) is the agent runtime's; the wake sink is absent without it.
        Description: "Interrupt System: a stack of pending interrupts with sealed reasons, and system pushes to the company owner.",
        Tags: ["company", "safety"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        services.TryAddSingleton<IInterruptReasonCipher>(sp => new GcBodyInterruptReasonCipher(sp.GetRequiredService<IGcBodyCodec>()));

        // The stack store is the Postgres provider's job (AddBazaarInterruptsPostgres, Bazaar.Server.Interrupts.Postgres); this component must not build it.

        // A pushed frame wakes the agent through its inbox (doc 06 wake reason "interrupt"). Needs the Agents inbox store.
        // Without the agent inbox a pushed frame wakes nobody; the frame itself is still stored. The sink is absent in that case.
        services.TryAddSingletonOrNull<IInterruptWakeSink>(
            "interrupts",
            "wake",
            [typeof(IInboxStore)],
            sp => new InboxInterruptWakeSink(sp.GetRequiredService<IInboxStore>()));

        // System producer (doc 24 section 3): one listener for the Health and Security seams, off until interrupt.system_targets says otherwise.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISettingContribution, InterruptSettingContribution>());
        services.TryAddSingleton<IInterruptGcResolver>(sp =>
            new InterruptGcResolver(sp.GetService<IPresenceStore>(), sp.GetService<IGeneralGcReader>()));
        services.TryAddSingleton(sp => new InterruptSystemProducer(
            sp.GetRequiredService<IInterruptStackService>(),
            sp.GetService<IInterruptSystemTargetsReader>(),
            sp.GetService<IAgentDirectoryReader>(),
            sp.GetService<IInterruptGcResolver>(),
            sp.GetService<ILogger<InterruptSystemProducer>>(),
            sp.GetService<IInterruptWakeSink>()));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IBuildBrokenListener, InterruptSystemProducer>(sp => sp.GetRequiredService<InterruptSystemProducer>()));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ITaintRaisedListener, InterruptSystemProducer>(sp => sp.GetRequiredService<InterruptSystemProducer>()));
    }
}
