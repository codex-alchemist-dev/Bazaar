using Bazaar.Server.Skimmer.Digest;
using Bazaar.Server.Skimmer.Rules;

namespace Bazaar.Server.Skimmer.Promotion;

/// <summary>The result of applying the live policy to one raw gate decision.</summary>
/// <param name="Final">The decision to record. <c>Shadow</c> is false: this is what the gate did.</param>
/// <param name="Wake">The wake to write before recording, or null when the message only waits in the digest.</param>
public sealed record PromotionOutcome(GateDecision Final, PromotionWake? Wake);

/// <summary>
/// Turns one raw gate decision (the rules stage and the scorer, as <see cref="Shadow.ShadowGate"/> computed them) into what the live gate
/// does (doc 13, "Placement" and "Scored cap"). A wake the policy does not allow becomes a defer, never a drop: the message stays in the
/// digest. The policy never turns a defer into a wake on its own.
/// </summary>
public sealed class PromotionPolicy(
    IScoredWakeLedger? ledger,
    ScorerOutageMonitor? outage = null,
    TimeProvider? time = null,
    IAgentCurfewProbe? curfew = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly ScorerOutageMonitor _outage = outage ?? new ScorerOutageMonitor();

    /// <summary>Applies the policy to one raw decision.</summary>
    public async Task<PromotionOutcome> ApplyAsync(GateDecision raw, PromotionSettings settings, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(raw);
        ArgumentNullException.ThrowIfNull(settings);

        var live = raw with { Shadow = false };
        ObserveScorer(raw);
        var reason = ReasonOf(raw, settings);
        if (reason is null)
        {
            return new PromotionOutcome(live with { Decision = GateDecisions.Defer }, null);
        }

        // Curfew (doc 13, "Design"): a wake the Skimmer starts on its own does not run in an agent's curfew unless the operator allows it.
        if (reason is PromotionReason.Scored or PromotionReason.Outage
            && !await CurfewAllowsAsync(raw.AgentId, settings, curfew, _time, ct).ConfigureAwait(false))
        {
            return new PromotionOutcome(live with { Decision = GateDecisions.Defer }, null);
        }

        // An outage wake is the operator's chosen policy for a dead scorer, not a scored wake, so the scored cap does not apply to it.
        if (reason != PromotionReason.Outage && !await WithinCapAsync(reason.Value, raw.AgentId, settings, ct).ConfigureAwait(false))
        {
            return new PromotionOutcome(live with { Decision = GateDecisions.Defer }, null);
        }

        return new PromotionOutcome(live with { Decision = GateDecisions.Wake }, new PromotionWake(raw.AgentId, raw.GcId, raw.Seq, reason.Value));
    }

    /// <summary>
    /// Feeds the outage monitor: a <c>scorer_failed</c> decision is one failed call, a scored or defaulted decision that carries a score is one
    /// good call. A rules decision and a rules-only pass never called the scorer, so they say nothing.
    /// </summary>
    private void ObserveScorer(GateDecision raw)
    {
        if (raw.Path == GatePaths.ScorerFailed)
        {
            _outage.RecordFailure();
        }
        else if (raw.Path is GatePaths.Scored or GatePaths.Default && raw.ScoreBasisPoints is not null)
        {
            _outage.RecordSuccess();
        }
    }

    /// <summary>The wake reason a raw decision asks for, or null when it asks for none.</summary>
    private PromotionReason? ReasonOf(GateDecision raw, PromotionSettings settings)
    {
        // Outage policy (doc 13, "Failure"): rules stand and the item stays deferred, unless the operator chose wake_all and the scorer is
        // in a full outage. Never on a single failed call, and never under the default policy.
        if (raw.Path == GatePaths.ScorerFailed)
        {
            return settings.OutagePolicy == Settings.SkimmerOutagePolicy.WakeAll && _outage.InOutage(settings.OutageFailureThreshold)
                ? PromotionReason.Outage
                : null;
        }

        if (raw.Decision != GateDecisions.Wake)
        {
            return null;
        }

        return raw.Path switch
        {
            GatePaths.Mention => PromotionReason.Mention,
            GatePaths.Dm => PromotionReason.Dm,
            GatePaths.Critical => PromotionReason.Critical,
            GatePaths.Scored => PromotionReason.Scored,
            _ => null,
        };
    }

    /// <summary>
    /// The scored cap (doc 13): <c>skimmer.scored_wake_cap_per_hour</c> live scored wakes per agent per hour. Mention-class wakes are exempt
    /// while <c>skimmer.mention_exempt_from_scored_cap</c> is true; when it is false they share the cap. Without a ledger the cap cannot be
    /// counted, so a scored wake is not allowed (fail closed); an exempt mention-class wake needs no count.
    /// </summary>
    private async Task<bool> WithinCapAsync(PromotionReason reason, Guid agentId, PromotionSettings settings, CancellationToken ct)
    {
        var mentionClass = reason is PromotionReason.Mention or PromotionReason.Dm or PromotionReason.Critical;
        if (mentionClass && settings.MentionExemptFromScoredCap)
        {
            return true;
        }

        if (ledger is null || settings.ScoredWakeCapPerHour <= 0)
        {
            return false;
        }

        try
        {
            var used = await ledger.CountLiveWakesAsync(
                agentId, _time.GetUtcNow() - PromotionSettings.CapWindow, scoredOnly: settings.MentionExemptFromScoredCap, ct).ConfigureAwait(false);
            return used < settings.ScoredWakeCapPerHour;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>
    /// True when a Skimmer-started wake may be written for the agent now. With <c>skimmer.forced_wake_in_curfew</c> true the curfew is not
    /// asked. Otherwise the agent must be known to be outside its curfew: in curfew, no probe, or a probe that cannot tell or fails all say
    /// no (fail closed). The wake then waits in the digest, which is delivered when the agent is next on shift.
    /// </summary>
    internal static async Task<bool> CurfewAllowsAsync(
        Guid agentId, PromotionSettings settings, IAgentCurfewProbe? probe, TimeProvider time, CancellationToken ct)
    {
        if (settings.ForcedWakeInCurfew)
        {
            return true;
        }

        if (probe is null)
        {
            return false;
        }

        try
        {
            return await probe.IsInCurfewAsync(agentId, time.GetUtcNow(), ct).ConfigureAwait(false) is false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return false;
        }
    }
}
