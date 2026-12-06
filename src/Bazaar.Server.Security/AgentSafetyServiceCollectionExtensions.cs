using Bazaar.Approvals;
using Bazaar.Degradation;
using Bazaar.Server.PsychWard.Abstractions;
using Bazaar.Server.Security.Budgets;
using Bazaar.Server.Security.KillSwitch;
using Bazaar.Server.Security.Policy;
using Bazaar.Server.Security.Taint;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Security;

/// <summary>Registration for the agent safety module: the kill switch, the token budgets and their adapters.</summary>
public static class AgentSafetyServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="KillSwitchEngine"/> (also as <see cref="IKillSwitchReader"/>), the token budget service (through <see cref="TokenBudgetServiceCollectionExtensions.AddAgentTokenBudgets"/>),
    /// <see cref="KillSwitchAuditAdapter"/>, <see cref="AgentContainmentAdapter"/> and the agent session taint reads
    /// (<see cref="AgentSessionTaintServiceCollectionExtensions.AddAgentSessionTaint"/>), with fail-closed Unavailable stand-ins
    /// for the kill switch, containment, nonce and token budget stores unless the host registers durable ones (Postgres) first
    /// (owner, 2026-12-06: no in-memory fallback in a default install).
    /// All are singletons and use TryAdd, so a host registration made before this call wins.
    /// </summary>
    /// <remarks>
    /// The caller must register these first: <see cref="Bazaar.Server.Security.Audit.IAuditLog"/>,
    /// <see cref="Quarantine.IVmPauser"/>, <see cref="Quarantine.IAgentTokenRevoker"/>,
    /// a durable <see cref="IKillSwitchStateStore"/> and <see cref="IContainmentStateStore"/> so stops survive a restart,
    /// <see cref="Approvals.IOwnerKeyRegistry"/> (the owner check for release), and a durable
    /// <see cref="ITokenBudgetStore"/> so budget counters survive a restart. Nothing here registers them. The host is not
    /// changed by this call; it calls this method when it composes the server.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">A configured token budget limit is below 1.</exception>
    public static IServiceCollection AddAgentSafety(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddAgentTokenBudgets(configuration);
        services.TryAddSingleton<IKillSwitchStateStore>(sp => new UnavailableKillSwitchStateStore(SafetyStoreDegradation.Report(sp, "kill-switch-state")));
        services.TryAddSingleton<IContainmentStateStore>(sp => new UnavailableContainmentStateStore(SafetyStoreDegradation.Report(sp, "containment-state")));
        services.TryAddSingleton<IKillSwitchAuditSink, KillSwitchAuditAdapter>();
        services.TryAddSingleton<INonceStore>(sp => new UnavailableNonceStore(SafetyStoreDegradation.Report(sp, "nonce-store")));
        services.TryAddSingleton<ContainmentReleaseGuard>();
        services.TryAddSingleton<IAgentContainment, AgentContainmentAdapter>();
        services.TryAddSingleton<KillSwitchEngine>();
        services.TryAddSingleton<IKillSwitchReader>(sp => sp.GetRequiredService<KillSwitchEngine>());
        services.AddAgentSessionTaint();
        return services;
    }

    /// <summary>
    /// Wraps the registered <see cref="IToolPolicyEngine"/> so repeated denials reach the Psych Ward (doc 26). Call after the
    /// engine and <see cref="IWardTriggerIntake"/> are registered. Does nothing when no engine is registered.
    /// </summary>
    public static IServiceCollection AddWardReportingForToolPolicy(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        var inner = services.LastOrDefault(d => d.ServiceType == typeof(IToolPolicyEngine));
        if (inner is null)
        {
            return services;
        }

        services.Remove(inner);
        services.TryAddSingleton(new DenialWindowOptions());
        // Without psych-ward the denials are not reported to the ward, and the policy engine works as before.
        services.AddSingleton<IToolPolicyEngine>(sp => sp.GetOptional<IWardTriggerIntake>("security", "ward-report") is { } intake
            ? new WardReportingToolPolicyEngine(
                (IToolPolicyEngine)ResolveInner(sp, inner),
                intake,
                sp.GetRequiredService<DenialWindowOptions>())
            : (IToolPolicyEngine)ResolveInner(sp, inner));
        return services;
    }

    private static object ResolveInner(IServiceProvider sp, ServiceDescriptor inner) =>
        inner.ImplementationInstance
        ?? (inner.ImplementationFactory is { } factory
            ? factory(sp)
            : ActivatorUtilities.CreateInstance(sp, inner.ImplementationType!));
}
