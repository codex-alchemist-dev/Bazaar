using Bazaar.Degradation;
using Bazaar.Server.Agents.LoopGuard;
using Bazaar.Server.Agents.Turns.Start;
using Bazaar.Server.Agents.Turns.Tools;
using Bazaar.Server.Gc.Create;
using Bazaar.Server.Gc.Read;
using Bazaar.Server.Gc.Write;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.PsychWard.Abstractions;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.Security.Policy;
using Bazaar.Server.Wire.Connection;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Jobs;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bazaar.RyuseiFuda.Orrery;

/// <summary>
/// RyuseiFuda schedule (doc 38, Layer 2) as a Bazaar Component. Registers <see cref="RyuseiTriggerService"/> with the caps
/// bound from <see cref="SectionName"/>, and the <see cref="RyuseiTickService"/> behind the <c>ryusei.trigger_tick</c> job.
/// It needs the stores of the storage provider (<c>Bazaar.RyuseiFuda.Postgres</c>), <see cref="ITransactionalAuditLog"/> and <see cref="TimeProvider"/>. The event
/// bridge and the agent tools come in later work packages (doc 38, WP-R6 to WP-R9).
/// </summary>
public sealed class RyuseiScheduleComponent : ICdaxModule
{
    /// <summary>Configuration section for the RyuseiFuda caps (doc 38, Settings).</summary>
    public const string SectionName = "Bazaar:Ryusei";

    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "ryusei",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        // audit stays hard: every trigger change must be audited, so the scheduler fails closed without it (doc 38, doc 15). gc is soft:
        // the event listener resolves IGcWakeSource and attach pings use the GC log. Without gc the schedule, the tick and the owner
        // pause and resume still run, event and attach triggers are idle, and health shows ryusei:event-listener as degraded
        // (docs/design/BAZAAR-COMPONENTS.md section 4.3).
        DependsOn: ["kanban", "audit"],
        SoftDependsOn: ["gc", "psych-ward"],
        Provides: ["feature:ryusei-schedule"],
        Description: "RyuseiFuda scheduling layer (Orrery). Plans work on a timed schedule and runs its scheduled tick job.",
        Tags: ["company", "work-life"]);

    public ComponentManifest Manifest => ManifestDefinition;

    /// <summary>
    /// The caps from the <see cref="SectionName"/> configuration, used when no settings store is registered. With a store, the
    /// <c>ryusei.*</c> settings replace them (<see cref="RyuseiSettings"/>). The wake cap is shared with the runtime (doc 06,
    /// doc 38), so <c>runtime.guard.wakes_per_hour</c> from <see cref="LoopGuardOptions"/> is the one value used for it, whatever
    /// the <c>Bazaar:Ryusei</c> section says.
    /// </summary>
    public static RyuseiLimits ResolveLimits(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var limits = new RyuseiLimits();
        configuration.GetSection(SectionName).Bind(limits);

        var guard = new LoopGuardOptions();
        configuration.GetSection(LoopGuardOptions.SectionName).Bind(guard);
        return limits with { MaxAgentWakesPerHour = guard.WakesPerHour };
    }

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        // The ryusei.* caps come from the settings store, read at each pass or request (doc 38, Settings), so a change applies
        // without a restart. Without a store, the configured caps apply.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISettingContribution, RyuseiSettingContribution>());
        var configured = ResolveLimits(configuration);
        services.TryAddSingleton<IRyuseiLimitsSource>(sp => sp.GetService<ISettingStore>() is { } store
            ? new SettingStoreRyuseiLimitsSource(store, configured.MaxAgentWakesPerHour)
            : new FixedRyuseiLimitsSource(configured));
        services.TryAddSingleton(configured);

        // The Observatory sink (doc 23, doc 38 WP-R10). The Observatory projector replaces this default when it lands.
        services.TryAddSingleton<IRyuseiObservatory>(NullRyuseiObservatory.Instance);
        services.TryAddSingleton(sp => new RyuseiTriggerService(
            sp.GetRequiredService<IRyuseiTriggerStore>(),
            sp.GetRequiredService<ITransactionalAuditLog>(),
            sp.GetRequiredService<IRyuseiLimitsSource>(),
            sp.GetRequiredService<IRyuseiObservatory>()));

        // Owner trigger list over the wire, as board chips (doc 38, Layer 2). Owner-only, like pause and resume.
        services.AddSingleton<IWireRequestHandler>(sp => new RyuseiTriggerListWireHandler(
            sp.GetRequiredService<IRyuseiTriggerStore>()));

        // Owner pause and resume over the wire (doc 38, Layer 2). Only the owner principal may change a trigger from a client.
        services.AddSingleton<IWireRequestHandler>(sp => new RyuseiTriggerWireHandler(
            sp.GetRequiredService<RyuseiTriggerService>(),
            sp.GetRequiredService<TimeProvider>(),
            RyuseiTriggerWireAction.Pause));
        services.AddSingleton<IWireRequestHandler>(sp => new RyuseiTriggerWireHandler(
            sp.GetRequiredService<RyuseiTriggerService>(),
            sp.GetRequiredService<TimeProvider>(),
            RyuseiTriggerWireAction.Resume));

        // Scheduler tick (doc 38, WP-R5): the job handler the poller runs for ryusei.trigger_tick.
        // The GC log takes attach pings (WP-R7). Null means no GC log is installed; attach fires then record an error.
        services.TryAddSingleton(sp => new RyuseiTickService(
            sp.GetRequiredService<IRyuseiTickStore>(),
            sp.GetRequiredService<IRyuseiLimitsSource>(),
            sp.GetRequiredService<TimeProvider>(),
            gcLog: sp.GetService<IGcLogWriter>(),
            gcCreate: sp.GetService<IGcEnsurer>(),
            ward: sp.GetService<IPsychWardAdmission>(),
            observatory: sp.GetRequiredService<IRyuseiObservatory>()));

        // The Psych Ward hook for guard trips (doc 38, WP-R8): the real ward through its port when it is composed, otherwise an admission that
        // logs "unavailable" at the point of use (the trip stays recorded and the trigger paused).
        services.TryAddSingleton<IPsychWardAdmission>(sp => sp.GetService<IPsychWardService>() is { } ward
            ? new WardPsychWardAdmission(ward)
            : new UnavailablePsychWardAdmission(sp.GetService<ILoggerFactory>()?.CreateLogger("Bazaar.RyuseiFuda.PsychWard")));

        // Chain depth of a fire-woken turn (doc 38, Chain depth): the trigger's chain_depth, read by fire id. The IRyuseiWakeDepthSource
        // is registered by the storage provider (Bazaar.RyuseiFuda.Postgres).

        // The Ryusei answer replaces the agent turns default (a null source), whichever component registers first.
        services.Replace(ServiceDescriptor.Singleton<IWakeChainDepthSource>(
            sp => new RyuseiWakeChainDepthSource(sp.GetRequiredService<IRyuseiWakeDepthSource>())));
        services.TryAddSingleton<RyuseiTickJobHandler>();
        services.AddSingleton<IJobHandler>(sp => sp.GetRequiredService<RyuseiTickJobHandler>());

        // The tick runs every minute (the floor for interval triggers, doc 38). Each bucket adds one job.
        services.AddSingleton(new RecurringJob(RyuseiTickJobHandler.JobKind, TimeSpan.FromMinutes(1)));

        // Event bridge (doc 38, WP-R6): GC and kanban events match event and watcher triggers. Watchers fire on the tick above.
        services.TryAddSingleton(sp => new RyuseiEventBridge(
            sp.GetRequiredService<IRyuseiEventStore>(),
            sp.GetRequiredService<IRyuseiLimitsSource>(),
            sp.GetRequiredService<IRyuseiObservatory>(),
            ward: sp.GetService<IPsychWardAdmission>()));
        services.TryAddSingleton(sp => new RyuseiEventListener(
            sp.GetRequiredService<IRyuseiEventSource>(),
            sp.GetRequiredService<RyuseiEventBridge>(),
            sp.GetRequiredService<IGcWakeSource>(),
            timeProvider: sp.GetRequiredService<TimeProvider>(),
            logger: sp.GetRequiredService<ILogger<RyuseiEventListener>>()));
        services.AddHostedServiceOrIdle("ryusei", "event-listener", [typeof(IGcWakeSource)], sp => sp.GetRequiredService<RyuseiEventListener>());
        // The door for event sources outside this module: the Vault and GitHub modules publish vault.changed and pr.* here.
        services.TryAddSingleton<IRyuseiExternalEventSink>(sp => new RyuseiExternalEventSink(
            sp.GetRequiredService<RyuseiEventBridge>(), sp.GetRequiredService<TimeProvider>()));

        // Agent tools (doc 38, WP-R9). They need the project the directory is built for, and the directory has no project
        // link in the database yet (see SqlRyuseiAgentDirectory in the storage provider, which registers the directory when
        // Bazaar:Ryusei:ProjectId is set). So no tool is offered until the operator sets it. Without it the model is never
        // offered ryusei.* tools.
        if (Guid.TryParse(configuration[$"{SectionName}:ProjectId"], out _))
        {
            // Policy for each tool (doc 15). Reading the list is autonomous. Changing a trigger is autonomous with a notice,
            // which hard taint escalates to owner approval. Every write has a quota, so a runaway agent is capped even
            // before the trigger guards (doc 38, Loop and runaway safeguards) run.
            services.AddSingleton(new ToolCapability(RyuseiToolContract.ListToolName, ToolTier.Autonomous, CapabilityClass.Read,
                SessionRoles.Reader | SessionRoles.Actor, new RateRule(120, TimeSpan.FromHours(1))));
            services.AddSingleton(new ToolCapability(RyuseiToolContract.ScheduleToolName, ToolTier.AutonomousWithNotice, CapabilityClass.Exec,
                SessionRoles.Actor, new RateRule(10, TimeSpan.FromHours(1))));
            services.AddSingleton(new ToolCapability(RyuseiToolContract.PauseToolName, ToolTier.AutonomousWithNotice, CapabilityClass.Exec,
                SessionRoles.Actor, new RateRule(30, TimeSpan.FromHours(1))));
            services.AddSingleton(new ToolCapability(RyuseiToolContract.CancelToolName, ToolTier.AutonomousWithNotice, CapabilityClass.Exec,
                SessionRoles.Actor, new RateRule(30, TimeSpan.FromHours(1))));

            // What a model is told about each tool. A turn is offered only the ones its allowlist names.
            foreach (var definition in RyuseiToolContract.Definitions)
            {
                services.AddSingleton(definition);
            }

            services.AddSingleton(sp => new ToolRegistration(RyuseiToolContract.ScheduleToolName, new RyuseiScheduleTool(
                sp.GetRequiredService<RyuseiTriggerService>(),
                sp.GetRequiredService<IRyuseiAgentDirectory>(),
                sp.GetRequiredService<TimeProvider>(),
                settings: sp.GetService<ISettingStore>())));
            services.AddSingleton(sp => new ToolRegistration(RyuseiToolContract.ListToolName, new RyuseiListTool(
                sp.GetRequiredService<RyuseiTriggerService>(),
                sp.GetRequiredService<IRyuseiAgentDirectory>())));
            services.AddSingleton(sp => new ToolRegistration(RyuseiToolContract.PauseToolName, new RyuseiPauseTool(
                sp.GetRequiredService<RyuseiTriggerService>(),
                sp.GetRequiredService<IRyuseiAgentDirectory>(),
                sp.GetRequiredService<TimeProvider>())));
            services.AddSingleton(sp => new ToolRegistration(RyuseiToolContract.CancelToolName, new RyuseiCancelTool(
                sp.GetRequiredService<RyuseiTriggerService>(),
                sp.GetRequiredService<IRyuseiAgentDirectory>(),
                sp.GetRequiredService<TimeProvider>())));
        }
    }
}
