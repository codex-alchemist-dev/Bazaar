using System.Globalization;
using Bazaar.Approvals;
using Bazaar.Degradation;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Tools;
using Bazaar.Server.CodingGit;
using Bazaar.Server.CodingPermissions;
using Bazaar.Server.Identity;
using Bazaar.Server.Security.Approvals;
using Bazaar.Server.Security.KillSwitch;
using Bazaar.Server.Security.Policy;
using Bazaar.Server.Security.Quarantine;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.CodingPermissions.Git;

/// <summary>Registration for the git-push provider of the coding permissions.</summary>
public static class CodingPermissionsGitServiceCollectionExtensions
{
    /// <summary>The module id, used for the degraded-part report.</summary>
    private const string _module = "coding-permissions-git";

    /// <summary>Configuration key of the store-read timeout in seconds.</summary>
    public const string ReadTimeoutKey = "Coding:Harness:StateReadTimeoutSeconds";

    /// <summary>
    /// Binds the agent state reader (quarantine, freeze, running turns, taint), the push grants, the push session records and the
    /// push session directory, and the agent freeze over the kill switch. The store-read timeout is read from
    /// <see cref="ReadTimeoutKey"/> (throws naming the key when it is bad). TryAdd: a registration made first wins.
    /// </summary>
    public static IServiceCollection AddBazaarCodingPushSessions(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        var timeout = ReadTimeout(configuration);

        // Every port below gates a push, so its stand-in fails closed: frozen, quarantined, hard-tainted, no session, deny.
        services.TryAddSingletonOrUnavailable<IAgentFreeze>(
            _module,
            "agent-freeze",
            [typeof(KillSwitchEngine)],
            sp => new KillSwitchAgentFreeze(sp.GetRequiredService<KillSwitchEngine>()),
            part => new UnavailableAgentFreeze(part));
        services.TryAddSingletonOrUnavailable<IAgentStateReader>(
            _module,
            "agent-state",
            [typeof(IQuarantineStore), typeof(IRunningTurnIndex), typeof(ISessionTaintStore)],
            sp => new AgentStateReader(
                sp.GetRequiredService<IQuarantineStore>(),
                sp.GetRequiredService<IAgentFreeze>(),
                sp.GetRequiredService<IRunningTurnIndex>(),
                sp.GetRequiredService<ISessionTaintStore>(),
                timeout),
            _ => UnavailableAgentStateReader.Instance);
        services.TryAddSingletonOrUnavailable<IPushSessionRecords>(
            _module,
            "push-session-records",
            [typeof(IRunningTurnIndex), typeof(ISessionTaintStore)],
            sp => new RunningTurnPushSessionRecords(
                sp.GetRequiredService<IRunningTurnIndex>(),
                sp.GetRequiredService<ISessionTaintStore>(),
                timeout,
                sp.GetRequiredService<IPushApprovalGrants>()),
            _ => NoPushSessionRecords.Instance);
        services.TryAddSingleton<IPushApprovalGrants>(sp => BuildGrants(sp, timeout));
        // The state reader is bound just above (a fail-closed stand-in when its sources are missing), so this need is always met.
        services.AddDegradationNeed(_module, "push-session-directory", typeof(IAgentStateReader));
        services.TryAddSingleton<IPushSessionDirectory>(sp => new AgentStatePushSessionDirectory(
            sp.GetRequiredService<IAgentStateReader>(),
            sp.GetRequiredService<IPushSessionRecords>()));
        return services;
    }

    /// <summary>
    /// Binds the push gate (<see cref="IPushGate"/>): the permission gate's verdict, with an owner approval request filed once for a
    /// push that needs one. The approval service is optional; without it nothing is filed and the push stays at "needs approval".
    /// </summary>
    public static IServiceCollection AddBazaarCodingPushGate(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IPushApprovalRequests>(sp => sp.GetService<ApprovalService>() is { } approvals
            ? new ApprovalServicePushRequests(approvals, sp.GetService<TimeProvider>() ?? TimeProvider.System)
            : NoPushApprovalRequests.Instance);
        services.TryAddSingleton<IPushGate>(sp => new ApprovalFilingPushGate(
            new PermissionGatePushGate(
                sp.GetRequiredService<IToolPermissionGate>(),
                sp.GetRequiredService<IPushSessionDirectory>(),
                sp.GetService<IPushApprovalGrants>() ?? NoPushApprovalGrants.Instance),
            sp.GetRequiredService<IPushSessionRecords>(),
            sp.GetRequiredService<IPushApprovalRequests>()));
        return services;
    }

    /// <summary>Binds <see cref="IGenericToolPolicy"/> to Server's <see cref="IToolPolicyEngine"/> (doc 15). The engine is the host's to bind.</summary>
    public static IServiceCollection AddBazaarCodingToolPolicy(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        // The push gate judges every push under the tool name "git.push" (class Push). The registry fails closed on a tool it does not know, so
        // without this entry no push could ever be allowed. Tier 1 with the same rate rule as git_push_draft_pr: hard taint escalates it to an approval (doc 17 [PROPOSED, 2026-12-12]).
        services.AddSingleton(new ToolCapability(PermissionGatePushGate.ToolName, ToolTier.AutonomousWithNotice, CapabilityClass.Push, SessionRoles.Actor, new RateRule(30, TimeSpan.FromHours(1))));
        services.TryAddSingletonOrUnavailable<IGenericToolPolicy>(
            _module,
            "tool-policy",
            [typeof(IToolPolicyEngine), typeof(CapabilityRegistry)],
            sp => new ToolPolicyEngineAdapter(
                sp.GetRequiredService<IToolPolicyEngine>(),
                sp.GetRequiredService<CapabilityRegistry>(),
                sp.GetService<TimeProvider>()),
            part => new DenyAllGenericToolPolicy(part));
        return services;
    }

    /// <summary>The approval-backed grants when an approval store, an owner key registry and a candidate source are bound; otherwise none, which keeps a hard-tainted push at "needs approval".</summary>
    private static IPushApprovalGrants BuildGrants(IServiceProvider sp, TimeSpan timeout)
    {
        var store = sp.GetService<IApprovalStore>();
        var keys = sp.GetService<IOwnerKeyRegistry>();
        var candidates = sp.GetService<IApprovedPushApprovalIds>();
        return store is null || keys is null || candidates is null
            ? NoPushApprovalGrants.Instance
            : new ApprovalStorePushGrants(candidates, store, keys, sp.GetService<TimeProvider>() ?? TimeProvider.System, timeout);
    }

    private static TimeSpan ReadTimeout(IConfiguration configuration)
    {
        var raw = configuration[ReadTimeoutKey];
        if (raw is null)
        {
            return TimeSpan.FromSeconds(2);
        }

        if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) || seconds is <= 0 or > 60)
        {
            throw new InvalidOperationException($"{ReadTimeoutKey} must be a number of seconds above 0 and at most 60.");
        }

        return TimeSpan.FromSeconds(seconds);
    }
}
