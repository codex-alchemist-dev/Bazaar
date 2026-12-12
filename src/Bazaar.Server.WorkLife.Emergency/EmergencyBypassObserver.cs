using System.Text.Json;
using Bazaar.Server.GcPing;
using Bazaar.Server.Interrupts;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.WorkLife.Scheduler.Abstractions;
using Cdax.Settings;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bazaar.Server.WorkLife.Emergency;

/// <summary>
/// The owner <c>emergency</c> bypass (docs/design/09 WP10, DECIDED C35). When the owner pushes an interrupt tagged <c>emergency</c> for an agent
/// that is on vacation (or, by setting, off shift or on a break), the agent is brought on shift and a message in the interrupt's chat says so,
/// with an @mention of the agent, so everyone in the chat sees why a vacationing agent is working. It never clears a provider limit.
/// </summary>
public sealed partial class EmergencyBypassObserver(
    IEmergencyBypass bypass,
    IGcPinger pinger,
    Func<Guid, CancellationToken, Task<string?>> agentName,
    ISettingStore? settings = null,
    IAuditLog? audit = null,
    TimeProvider? time = null,
    ILogger<EmergencyBypassObserver>? logger = null) : IInterruptStackObserver
{
    /// <summary>The audit kind written for each bypass.</summary>
    public const string AuditKind = "work_life.emergency.bypass";

    private readonly ILogger _log = (ILogger?)logger ?? NullLogger.Instance;

    /// <inheritdoc />
    public async Task OnPushedAsync(InterruptFrame frame, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (!InterruptWakePolicy.BypassesVacation(frame.Source, frame.Emergency))
        {
            return;
        }

        try
        {
            var curfew = await ReadAsync(WorkLifeSettings.EmergencyBypassesCurfew, cancellationToken).ConfigureAwait(false);
            var onBreak = await ReadAsync(WorkLifeSettings.EmergencyBypassesBreak, cancellationToken).ConfigureAwait(false);
            var outcome = await bypass.BypassAsync(frame.AgentId, curfew, onBreak, cancellationToken).ConfigureAwait(false);
            if (outcome is EmergencyOutcome.AlreadyOnShift or EmergencyOutcome.UnknownAgent or EmergencyOutcome.NotBypassed)
            {
                return;
            }

            await AnnounceAsync(frame, outcome, cancellationToken).ConfigureAwait(false);
            await RecordAsync(frame, outcome, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            // The stack row is the truth and the wake is already queued; a failed bypass leaves the interrupt waiting for the shift.
            LogFailed(_log, ex, frame.AgentId);
        }
    }

    /// <inheritdoc />
    public Task OnPushRefusedAsync(Guid agentId, InterruptSource source, Guid gcId, CancellationToken cancellationToken = default) => Task.CompletedTask;

    /// <inheritdoc />
    public Task OnPoppedAsync(InterruptFrame popped, InterruptFrame? resumed, CancellationToken cancellationToken = default) => Task.CompletedTask;

    private async ValueTask<bool> ReadAsync(SettingKey<bool> key, CancellationToken ct) =>
        settings is null ? key.Default : await settings.GetAsync(key, cancellationToken: ct).ConfigureAwait(false);

    private async Task AnnounceAsync(InterruptFrame frame, EmergencyOutcome outcome, CancellationToken ct)
    {
        var name = await agentName(frame.AgentId, ct).ConfigureAwait(false) ?? frame.AgentId.ToString("D");
        await pinger.PostAsync(frame.GcId, frame.AgentId, $"emergency:{frame.Id:N}", EmergencyText.Announcement(frame.AgentId, name, outcome), ct).ConfigureAwait(false);
    }

    private async Task RecordAsync(InterruptFrame frame, EmergencyOutcome outcome, CancellationToken ct)
    {
        if (audit is null)
        {
            return;
        }

        var payload = JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["agent_id"] = frame.AgentId.ToString("D"),
            ["frame_id"] = frame.Id.ToString("D"),
            ["outcome"] = outcome.ToString(),
        });
        await audit.AppendAsync(new AuditEntry((time ?? TimeProvider.System).GetUtcNow(), "work-life", AuditKind, payload), ct).ConfigureAwait(false);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The emergency bypass for agent {AgentId} failed; the interrupt waits for the agent's shift.")]
    private static partial void LogFailed(ILogger logger, Exception exception, Guid agentId);
}

/// <summary>The wording of the emergency line, in one place so tests and the doc agree.</summary>
public static class EmergencyText
{
    /// <summary>The visible message: names the agent, the reason it is working and what stays as it was.</summary>
    public static IReadOnlyList<PingPart> Announcement(Guid agentId, string name, EmergencyOutcome outcome)
    {
        var state = outcome switch
        {
            EmergencyOutcome.BypassedVacation => "on vacation",
            EmergencyOutcome.BypassedBreak => "on a break",
            _ => "off shift",
        };
        return
        [
            PingPart.Mention(agentId, name),
            PingPart.Text($", you are {state}, and the owner tagged this interrupt emergency, so you are called in now. You rest again when your schedule says so. A provider limit still applies."),
        ];
    }
}
