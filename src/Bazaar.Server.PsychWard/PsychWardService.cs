using Bazaar.Server.Presence.Sources.Abstractions;
using Bazaar.Server.PsychWard.Abstractions;

namespace Bazaar.Server.PsychWard;

/// <summary>
/// The Psych Ward (docs/design/26-fun-systems.md, section 1). Writes no GC entries itself: the host reacts to the stays it
/// returns. No score is attached to a stay, and the check-in text grants nothing. Transitions run one at a time so two
/// triggers for the same agent open one stay. When an <see cref="IWardStateSink"/> is present, each saved admission or discharge is
/// reported to it after the save (doc 23); a sink failure never fails the transition and goes to <c>onPresenceFailure</c>.
/// </summary>
public sealed class PsychWardService(
    IWardStayStore stays,
    IVentStore vents,
    PsychWardSettings settings,
    TimeProvider? time = null,
    IWardStateSink? presence = null,
    Action<Exception>? onPresenceFailure = null,
    IWardJournal? journal = null,
    IWardAvailabilityProbe? availability = null,
    Bazaar.Server.Alerts.IAlertPublisher? alerts = null) : IPsychWardService, IDisposable
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly IWardJournal _journal = journal ?? new UnavailableWardJournal();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly PsychWardSettings _settings = Validated(settings);

    private static PsychWardSettings Validated(PsychWardSettings value)
    {
        ArgumentNullException.ThrowIfNull(value);
        value.Validate();
        return value;
    }

    /// <summary>Tells the presence sink about a saved admission or discharge. Best effort: the stay is already saved.</summary>
    /// <summary>The Alert module producer id for ward stays.</summary>
    public const string AlertProducer = "psych-ward";

    private static string AlertFingerprint(Guid agentId) => $"ward.admission:{agentId:N}";

    /// <summary>
    /// An admission is a yellow alert so the owner and the agent's peers see it (doc 96 section 2, row 9). The Ward keeps its own rules:
    /// the alert never admits, restricts or discharges anyone, and a failure to publish never fails the admission. Identifiers only.
    /// </summary>
    private async Task PublishAdmissionAsync(WardStay stay, CancellationToken ct)
    {
        if (alerts is null)
        {
            return;
        }

        try
        {
            await alerts.PublishAsync(
                new Bazaar.Server.Alerts.AlertPublication(
                    AlertProducer,
                    "ward.admission",
                    AlertFingerprint(stay.AgentId),
                    "yellow",
                    $"ward-stay:{stay.Id:D}",
                    new Dictionary<string, string>
                    {
                        ["stay"] = stay.Id.ToString("D"),
                        ["agent"] = stay.AgentId.ToString("D"),
                        ["trigger"] = stay.Trigger.ToString(),
                    }),
                ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _ = ex; // the alert is a courtesy; the stay is already recorded
        }
    }

    private async Task ResolveAdmissionAsync(WardStay stay, CancellationToken ct)
    {
        if (alerts is null)
        {
            return;
        }

        try
        {
            await alerts.ResolveAsync(AlertFingerprint(stay.AgentId), AlertProducer, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _ = ex;
        }
    }

    private async Task ReportStayAsync(WardStay stay, CancellationToken ct)
    {
        if (presence is null)
        {
            return;
        }

        try
        {
            await presence.OnStayChangedAsync(stay, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
        {
            onPresenceFailure?.Invoke(ex);
        }
    }

    /// <inheritdoc />
    public async Task<WardOutcome> AdmitAsync(Guid agentId, WardTrigger trigger, string? detail, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var current = await stays.GetLatestAsync(agentId, cancellationToken).ConfigureAwait(false);
            if (current is { IsAdmitted: true })
            {
                return WardOutcome.Refuse("The agent is already admitted.", current);
            }

            if (trigger is not WardTrigger.OwnerReferral && _settings.AdmissionMode == WardAdmissionMode.OwnerOnly)
            {
                return WardOutcome.Refuse("Admission is owner-only; the owner must admit this agent.", current);
            }

            var admittedAt = await AdmissionTimeAsync(agentId, trigger, cancellationToken).ConfigureAwait(false);
            var stay = new WardStay(Guid.CreateVersion7(), agentId, trigger, detail, admittedAt);
            try
            {
                await stays.SaveAsync(stay, cancellationToken).ConfigureAwait(false);
            }
            catch (WardStayConflictException)
            {
                var winner = await stays.GetLatestAsync(agentId, cancellationToken).ConfigureAwait(false);
                return WardOutcome.Refuse("The agent is already admitted.", winner);
            }

            await ReportStayAsync(stay, cancellationToken).ConfigureAwait(false);
            await _journal.AdmittedAsync(stay, cancellationToken).ConfigureAwait(false);
            await PublishAdmissionAsync(stay, cancellationToken).ConfigureAwait(false);
            return WardOutcome.Accept(stay);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// When the stay counts from. An owner referral and <c>admit_now</c> count from now. Under <c>queue_next_shift</c>, an
    /// admission during the agent's curfew counts from its next shift start; restrictions still apply at once.
    /// </summary>
    private async Task<DateTimeOffset> AdmissionTimeAsync(Guid agentId, WardTrigger trigger, CancellationToken ct)
    {
        var now = _time.GetUtcNow();
        if (availability is null || trigger is WardTrigger.OwnerReferral || _settings.CurfewBehaviour != WardCurfewBehaviour.QueueNextShift)
        {
            return now;
        }

        var curfew = await availability.GetCurfewAsync(agentId, ct).ConfigureAwait(false);
        return curfew is { InCurfew: true, NextShiftStartsAt: { } next } && next > now ? next : now;
    }

    /// <inheritdoc />
    public async Task<WardOutcome> CheckInAsync(Guid agentId, WardCheckIn checkIn, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(checkIn);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var current = await stays.GetLatestAsync(agentId, cancellationToken).ConfigureAwait(false);
            if (current is not { IsAdmitted: true })
            {
                return WardOutcome.Refuse("There is no active stay to check in to.", current);
            }

            var updated = current with { CheckIn = checkIn };
            await stays.SaveAsync(updated, cancellationToken).ConfigureAwait(false);
            await _journal.CheckedInAsync(updated, cancellationToken).ConfigureAwait(false);
            return WardOutcome.Accept(updated);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<WardOutcome> DischargeAsync(Guid agentId, DischargeRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var current = await stays.GetLatestAsync(agentId, cancellationToken).ConfigureAwait(false);
            if (current is not { IsAdmitted: true })
            {
                return WardOutcome.Refuse("There is no active stay to discharge.", current);
            }

            if (!request.IsOwner)
            {
                if (_settings.DischargeBy == WardDischargeBy.Owner)
                {
                    return WardOutcome.Refuse("Only the owner may discharge this agent.", current);
                }

                if (request.ReviewerId is null || request.ReviewerId == agentId || !request.ReviewerIsClean)
                {
                    return WardOutcome.Refuse("A reviewer must be another agent with no tie to the failure and no taint.", current);
                }
            }

            var now = _time.GetUtcNow();
            var earliest = current.AdmittedAt.AddMinutes(_settings.MinStayMinutes);
            if (now < earliest)
            {
                return WardOutcome.Refuse($"The minimum stay has not passed (until {earliest:O}).", current);
            }

            var updated = current with { DischargedAt = now, ReviewerId = request.IsOwner ? null : request.ReviewerId };
            await stays.SaveAsync(updated, cancellationToken).ConfigureAwait(false);
            await ReportStayAsync(updated, cancellationToken).ConfigureAwait(false);
            await _journal.DischargedAsync(updated, cancellationToken).ConfigureAwait(false);
            await ResolveAdmissionAsync(updated, cancellationToken).ConfigureAwait(false);
            return WardOutcome.Accept(updated);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<WardRestrictions> GetRestrictionsAsync(Guid agentId, CancellationToken cancellationToken)
    {
        var current = await stays.GetLatestAsync(agentId, cancellationToken).ConfigureAwait(false);
        return current is { IsAdmitted: true } ? WardRestrictions.Admitted : WardRestrictions.None;
    }

    /// <inheritdoc />
    public async Task<WardOverview> GetOverviewAsync(CancellationToken cancellationToken) =>
        new(
            await stays.ListActiveAsync(cancellationToken).ConfigureAwait(false),
            await vents.ListByStatusAsync(VentStatus.Held, cancellationToken).ConfigureAwait(false));

    /// <inheritdoc />
    public void Dispose() => _gate.Dispose();
}
