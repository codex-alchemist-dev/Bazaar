using Bazaar.Server.Agents.Scheduling;
using Bazaar.Souls.Abstractions;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Company.Constitution.Gate;

/// <summary>
/// The Constitution's wake gate (docs/design/24, section 1, Acknowledgement gate; PROPOSED): an agent takes no wake until the Soul it
/// runs under has acknowledged the commit in force. It plugs into the turn loop as an <see cref="IAsyncAgentWakeGate"/>.
/// <list type="bullet">
/// <item>Setting <c>constitution.activation_gate</c> off (the default) or unreadable as off: every wake is allowed.</item>
/// <item>Souls not composed (no <see cref="ISoulBindings"/>) or the acknowledgement service missing: the gate cannot answer, logs
/// "unavailable" once per reason and allows (degrade, do not fail).</item>
/// <item>Gate on and everything present: the agent's Soul is resolved through <see cref="ISoulBindings"/>; no Soul denies; otherwise
/// <see cref="IConstitutionAckService.CheckActivationAsync"/> decides, and it fails closed with no accepted commit.</item>
/// <item>A store error is not "unavailable": it throws and the wake loop denies the wake.</item>
/// </list>
/// </summary>
public sealed partial class ConstitutionWakeGate(
    IServiceProvider services,
    ILogger<ConstitutionWakeGate> logger) : IAsyncAgentWakeGate
{
    private int _loggedNoSouls;
    private int _loggedNoAckService;

    /// <inheritdoc />
    public async ValueTask<WakeGateDecision> CheckAsync(Guid agentId, CancellationToken cancellationToken)
    {
        var setting = (IConstitutionGateSettingReader?)services.GetService(typeof(IConstitutionGateSettingReader));
        if (setting is null || !await setting.IsEnabledAsync(cancellationToken).ConfigureAwait(false))
            return WakeGateDecision.Allow;

        var souls = (ISoulBindings?)services.GetService(typeof(ISoulBindings));
        if (souls is null)
        {
            if (Interlocked.Exchange(ref _loggedNoSouls, 1) == 0)
                LogSoulsUnavailable(logger);
            return WakeGateDecision.Allow;
        }

        IConstitutionAckService? ack;
        try
        {
            ack = (IConstitutionAckService?)services.GetService(typeof(IConstitutionAckService));
        }
        catch (InvalidOperationException)
        {
            // A provider the service needs is not composed (no acceptance source or ack store).
            ack = null;
        }

        if (ack is null)
        {
            if (Interlocked.Exchange(ref _loggedNoAckService, 1) == 0)
                LogAckUnavailable(logger);
            return WakeGateDecision.Allow;
        }

        var soul = await souls.ResolveAsync(agentId, cancellationToken).ConfigureAwait(false);
        if (soul is not { IsValid: true })
            return WakeGateDecision.Deny("The agent has no Soul to acknowledge the Constitution, so it is not woken.");

        var decision = await ack.CheckActivationAsync(soul.Value.SoulId, cancellationToken).ConfigureAwait(false);
        return decision.Allowed
            ? WakeGateDecision.Allow
            : WakeGateDecision.Deny(decision.Reason switch
            {
                ConstitutionGateReason.NoAcceptedConstitution => "The owner has accepted no Constitution commit.",
                ConstitutionGateReason.AcknowledgementOutdated => "The Constitution changed; the Soul must acknowledge the new commit.",
                _ => "The Soul has not acknowledged the Constitution.",
            });
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Constitution wake gate unavailable: the Souls module is not composed, so agents are not checked.")]
    private static partial void LogSoulsUnavailable(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Constitution wake gate unavailable: no acknowledgement service can be built (acceptance source or store missing), so agents are not checked.")]
    private static partial void LogAckUnavailable(ILogger logger);
}
