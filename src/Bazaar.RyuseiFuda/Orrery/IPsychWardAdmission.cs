using Bazaar.Server.PsychWard.Abstractions;
using Microsoft.Extensions.Logging;

namespace Bazaar.RyuseiFuda.Orrery;

/// <summary>
/// One guard trip that admits a trigger's target agents to the Psych Ward (doc 38, Loop and runaway safeguards; doc 26, section 1).
/// </summary>
/// <param name="TriggerId">The trigger the trip paused.</param>
/// <param name="Trip">The refusal that tripped the guard (chain depth, the daily cap or the refusal streak).</param>
/// <param name="GuardKind">The <c>guard_event.kind</c> written for the trip.</param>
/// <param name="AgentIds">The trigger's target agents, the agents involved in the trip.</param>
public sealed record PsychWardAdmission(Guid TriggerId, RyuseiRefusal Trip, string GuardKind, IReadOnlyList<Guid> AgentIds);

/// <summary>
/// The Psych Ward hook for RyuseiFuda guard trips (doc 38, "the Psych Ward is the place for a loop trip"). The scheduler calls it
/// after the trip's transaction commits. Without a Psych Ward bound the host falls back to
/// <see cref="UnavailablePsychWardAdmission"/>; the trip is still recorded in <c>guard_event</c> and the trigger stays paused.
/// </summary>
public interface IPsychWardAdmission
{
    /// <summary>Admits the agents in <paramref name="admission"/> to the Psych Ward. Called once per trip.</summary>
    Task AdmitAsync(PsychWardAdmission admission, CancellationToken ct);
}

/// <summary>
/// The real <see cref="IPsychWardAdmission"/>: admits every agent of the trip through the Psych Ward port (doc 26, section 1; doc 38).
/// An agent already in the ward keeps its one stay, and owner-only admission mode refuses the automatic admission.
/// </summary>
public sealed class WardPsychWardAdmission(IPsychWardService ward) : IPsychWardAdmission
{
    /// <inheritdoc />
    public async Task AdmitAsync(PsychWardAdmission admission, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(admission);
        var detail = $"{admission.GuardKind}: {admission.Trip}";
        foreach (var agentId in admission.AgentIds.Distinct())
        {
            await ward.AdmitAsync(agentId, WardTrigger.LoopGuard, detail, ct).ConfigureAwait(false);
        }
    }
}

/// <summary>
/// The <see cref="IPsychWardAdmission"/> used when the host composes no Psych Ward: it admits nobody and says so in the log
/// ("unavailable: IPsychWardService not bound"). The trip stays in <c>guard_event</c> and the trigger stays paused.
/// </summary>
public sealed partial class UnavailablePsychWardAdmission(ILogger? logger = null) : IPsychWardAdmission
{
    /// <inheritdoc />
    public Task AdmitAsync(PsychWardAdmission admission, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(admission);
        if (logger is not null)
        {
            LogUnavailable(logger, admission.TriggerId, admission.GuardKind);
        }

        return Task.CompletedTask;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Psych Ward unavailable: IPsychWardService not bound; trigger {TriggerId} tripped ({GuardKind}) and nobody was admitted")]
    private static partial void LogUnavailable(ILogger logger, Guid triggerId, string guardKind);
}
