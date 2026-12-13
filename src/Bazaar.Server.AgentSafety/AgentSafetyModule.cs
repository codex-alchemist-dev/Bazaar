using Bazaar.Approvals;
using Bazaar.Degradation;
using Bazaar.Server.Agents.Scheduling;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.AgentSafety.Anomaly;
using Bazaar.Server.AgentSafety.AutoContainment;
using Bazaar.Server.AgentSafety.Budgets;
using Bazaar.Server.AgentSafety.Containment;
using Bazaar.Server.AgentSafety.Startup;
using Bazaar.Server.AgentSafety.Wake;
using Bazaar.Server.Gc.Write;
using Bazaar.Server.Identity.Leases;
using Bazaar.Server.Security;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.Security.Budgets;
using Bazaar.Server.Security.KillSwitch;
using Bazaar.Server.Security.Quarantine;
using Bazaar.Server.VmEgress;
using Bazaar.Server.VmMounts.Abstractions;
using Bazaar.Server.Vms.Environments;
using Bazaar.Server.Vms.Lifecycle;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.AgentSafety;

/// <summary>
/// The agent safety module's composition: durable stores, the real containment adapters, and the startup gate. The host calls this
/// once and holds no feature code itself.
/// </summary>
/// <remarks>
/// Durable implementations are registered before <c>AddAgentSafety</c>, so its in-memory defaults (TryAdd) never take effect. The Postgres
/// nonce and containment record stores are registered by <c>AddBazaarAgentSafetyPostgres</c> (Bazaar.Server.AgentSafety.Postgres), which the host
/// calls first.
/// The VM pauser is real when the Vms lifecycle is composed; otherwise it is fail closed. The token revoker is real and runs over
/// the Identity lease store. A containment enforcer starts after the gate and re-applies containment for agents contained before the start.
/// </remarks>
public static class AgentSafetyModule
{
    private const string _module = "agent-safety";

    /// <summary>Registers the module. Expects the shared <c>NpgsqlDataSource</c> and the Identity lease store to be registered already.</summary>
    public static IServiceCollection AddBazaarAgentSafetyModule(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        // Postgres when a data source is bound; otherwise the fail-closed Unavailable stand-ins (owner, 2026-12-06): every effect is denied,
        // contained agents stay contained, budget consumption is denied. Nothing is kept in process memory.
        services.AddBazaarSafetyStatePostgres();
        services.AddBazaarApprovals();
        services.TryAddSingleton<IAgentContainmentCheck, StoreAgentContainmentCheck>();
        // Without audit the kill switch records an engage nowhere and refuses a resume (a stop is never lifted without a record).
        services.TryAddSingletonOrUnavailable<IKillSwitchAuditSink>(
            _module,
            "kill-switch-audit",
            [typeof(IAuditLog)],
            sp => new KillSwitchAuditAdapter(sp.GetRequiredService<IAuditLog>()),
            part => new UnavailableKillSwitchAuditSink(part));
        // Without identity's lease store tokens cannot be revoked: contain throws, so the stop stays in force and the gap is visible.
        services.TryAddSingletonOrUnavailable<IAgentTokenRevoker>(
            _module,
            "token-revoke",
            [typeof(ICredentialLeaseStore)],
            sp => new LeaseTokenRevoker(sp.GetRequiredService<ICredentialLeaseStore>()),
            _ => new UnavailableTokenRevoker());
        // The agent's VMs for the pauser, over the Vms environment repository. Null without the repository, which leaves the pauser unavailable.
        services.TryAddSingletonOrNull<IAgentVmDirectory>(
            _module,
            "vm-directory",
            [typeof(IEnvironmentRepository)],
            sp => new RepositoryAgentVmDirectory(sp.GetRequiredService<IEnvironmentRepository>()));
        services.AddDegradationNeed(_module, "vm-pause", typeof(VmLifecycleService), typeof(IVmBackend), typeof(IAgentVmDirectory));
        services.TryAddSingleton<IVmPauser>(sp =>
            sp.GetService<VmLifecycleService>() is { } lifecycle
            && sp.GetService<IVmBackend>() is { } backend
            && sp.GetService<IAgentVmDirectory>() is { } vms
                ? new VmContainmentPauser(vms, lifecycle, backend)
                : new UnavailableVmPauser());

        // Contain also blocks egress and detaches mounts: the real adapter is wrapped by the network and mount decorator. Replace, not
        // TryAdd, so the result does not depend on whether AddAgentSafety, the host or VmMounts registered first (their defaults are
        // TryAdds); a registration made after this call is a deliberate host override and wins. Modules that are not composed are
        // handled by the decorator: loud on contain, "nothing to lift" on release. Tune GuestScrubOptions and ContainmentOptions with
        // services.Configure.
        services.AddOptions<GuestScrubOptions>();
        services.AddOptions<ContainmentOptions>();
        // Without the audit log or the owner key registry the real adapter cannot be built: the stand-in contains as far as it can,
        // throws, never issues a release challenge and denies every release.
        Type[] containmentNeeds = [typeof(IAuditLog), typeof(IOwnerKeyRegistry), typeof(INonceStore), typeof(IContainmentStateStore), typeof(IAgentTokenRevoker), typeof(IVmPauser)];
        services.AddDegradationNeed(_module, "containment", containmentNeeds);
        services.Replace(ServiceDescriptor.Singleton<IAgentContainment>(sp =>
        {
            var revoker = sp.GetRequiredService<IAgentTokenRevoker>();
            var time = sp.GetService<TimeProvider>();
            // No contained-agent store (no database): the real adapter would stop a contain before it pauses or revokes, so the stand-in
            // is used. It records nothing, still revokes and pauses on a contain, and denies every release.
            var degraded = sp.Missing(_module, "containment", containmentNeeds)
                ?? (sp.GetRequiredService<IContainmentStateStore>() as UnavailableContainmentStateStore)?.Part;
            if (degraded is not null)
            {
                return new UnavailableAgentContainment(
                    degraded,
                    sp.GetRequiredService<IContainmentStateStore>(),
                    revoker,
                    sp.GetRequiredService<IVmPauser>(),
                    time);
            }

            var audit = sp.GetRequiredService<IAuditLog>();
            var adapter = new AgentContainmentAdapter(
                sp.GetRequiredService<IVmPauser>(),
                revoker,
                sp.GetRequiredService<IOwnerKeyRegistry>(),
                audit,
                sp.GetRequiredService<INonceStore>(),
                sp.GetRequiredService<IContainmentStateStore>(),
                time);
            return new NetworkAndMountContainment(
                adapter,
                revoker,
                sp.GetService<IEgressPolicy>(),
                sp.GetService<IMountManager>(),
                audit,
                sp.GetRequiredService<IOptions<ContainmentOptions>>().Value,
                time,
                sp.GetService<ILogger<NetworkAndMountContainment>>());
        }));
        services.Replace(ServiceDescriptor.Singleton<IGuestScrubber>(sp =>
            sp.GetService<VmLifecycleService>() is { } lifecycle
                ? new VmGuestScrubber(lifecycle, sp.GetRequiredService<IOptions<GuestScrubOptions>>().Value)
                : new UnavailableGuestScrubber()));

        services.AddAgentSafety(configuration);
        // The agent's token quota (doc 48 section 11) bites in two places: the turn runner checks it before each model call and books what the
        // call used, and the wake loop does not wake an agent whose quota is used up. Both fail closed when the spend cannot be read.
        // A stop is shown in the agent's last GC (owner, 2026-12-12). Without the GC log or the last-GC source there is nowhere to show it:
        // the notifier is null and the stop stays silent in chat, as before.
        services.TryAddSingletonOrNull<QuotaStopNotifier>(
            _module,
            "quota-notice",
            [typeof(IGcLogWriter), typeof(IAgentLastGcSource)],
            sp => ActivatorUtilities.CreateInstance<QuotaStopNotifier>(sp));
        services.TryAddSingleton<ITurnTokenBudget, TurnTokenBudgetAdapter>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IAsyncAgentWakeGate, TokenBudgetWakeGate>());
        // A canary report is never dropped: without the kill switch engine the sink throws.
        services.TryAddSingletonOrUnavailable<ICanarySink>(
            _module,
            "canary",
            [typeof(KillSwitchEngine)],
            sp => ActivatorUtilities.CreateInstance<CanaryContainmentSink>(sp),
            part => new UnavailableCanarySink(part));

        // Without the kill switch engine there is nothing to wait for, so the gate idles; the wake gate below denies every wake.
        services.AddHostedServiceOrIdle(
            _module,
            "startup-gate",
            [typeof(KillSwitchEngine)],
            sp => new KillSwitchStartupGate(sp.GetRequiredService<KillSwitchEngine>()));

        // After the gate: re-applies containment for agents that were contained before this start. A background sweeper, so it idles
        // when its stores are missing; nothing it could contain is known then.
        services.AddHostedServiceOrIdle(
            _module,
            "containment-enforcer",
            [typeof(IContainmentStateStore), typeof(IAgentTokenRevoker), typeof(IVmPauser)],
            sp => new ContainmentEnforcer(
                sp.GetRequiredService<IContainmentStateStore>(),
                sp.GetRequiredService<IAgentTokenRevoker>(),
                sp.GetRequiredService<IVmPauser>(),
                sp.GetRequiredService<ILogger<ContainmentEnforcer>>(),
                sp.GetService<TimeProvider>(),
                releaseGuard: sp.GetService<ContainmentReleaseGuard>()));
        services.AddBazaarAnomalyDetection();
        services.AddBazaarAutoContainment();
        // The wake loop (doc 06) asks the kill switch before every wake. Replace, so the answer does not depend on registration order.
        // Without the engine every wake is denied.
        services.AddDegradationNeed(_module, "wake-gate", typeof(KillSwitchEngine));
        services.Replace(ServiceDescriptor.Singleton<IAgentWakeGate>(sp =>
            sp.Missing(_module, "wake-gate", [typeof(KillSwitchEngine)]) is { } degraded
                ? new UnavailableWakeGate(degraded)
                : new KillSwitchWakeGate(sp.GetRequiredService<KillSwitchEngine>())));
        return services;
    }
}
