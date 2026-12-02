using Cdax.Core;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.IssueFiler;

/// <summary>What deciding a hold did.</summary>
public enum HoldOutcome
{
    /// <summary>Approved and filed.</summary>
    Filed,

    /// <summary>An existing issue with the marker was adopted instead of creating one.</summary>
    Adopted,

    /// <summary>Rejected; nothing was sent.</summary>
    Rejected,

    /// <summary>The decider is not a person.</summary>
    NotPermitted,

    /// <summary>No such hold, or it was already decided or expired.</summary>
    NotFound,

    /// <summary>A rate cap stopped it; the hold stays pending.</summary>
    Deferred,

    /// <summary>The sink failed or the text no longer passes the gate; the hold stays pending.</summary>
    Failed,
}

/// <summary>
/// Hold approval (doc 70 sections 6.3 step 4 and 9.1). Only a <c>user</c> principal decides: an agent, service or system cannot approve or
/// reject. Approval files the stored, already redacted draft; the draft is checked by the gate again, rate limited and deduplicated by
/// marker like any other filing. The hold is decided, and its body deleted, only after the sink call succeeded, so a failure leaves it
/// pending for another try.
/// </summary>
public sealed class IssueHoldService
{
    private readonly IssueFilerOptions _options;
    private readonly IssueRedactionGate _gate;
    private readonly IIssueLedgerWriter _ledger;
    private readonly IIssueHoldStore _holds;
    private readonly IIssueGroupStore _groups;
    private readonly IIssueRefStore _refs;
    private readonly IIssueRateStore _rates;
    private readonly IIssueSink? _sink;
    private readonly TimeProvider _clock;

    /// <summary>Creates the service.</summary>
    public IssueHoldService(
        IOptions<IssueFilerOptions> options,
        IssueRedactionGate gate,
        IIssueLedgerWriter ledger,
        IIssueHoldStore holds,
        IIssueGroupStore groups,
        IIssueRefStore refs,
        IIssueRateStore rates,
        IEnumerable<IIssueSink> sinks,
        TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(sinks);
        _options = options.Value;
        _gate = gate ?? throw new ArgumentNullException(nameof(gate));
        _ledger = ledger ?? throw new ArgumentNullException(nameof(ledger));
        _holds = holds ?? throw new ArgumentNullException(nameof(holds));
        _groups = groups ?? throw new ArgumentNullException(nameof(groups));
        _refs = refs ?? throw new ArgumentNullException(nameof(refs));
        _rates = rates ?? throw new ArgumentNullException(nameof(rates));
        _sink = sinks.FirstOrDefault(s => string.Equals(s.SinkId, _options.SinkId, StringComparison.Ordinal));
        _clock = clock ?? TimeProvider.System;
    }

    /// <summary>Approves or rejects a hold.</summary>
    public async ValueTask<HoldOutcome> DecideAsync(Guid holdId, Principal decidedBy, bool approve, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(decidedBy);
        if (decidedBy.Kind != PrincipalKind.User)
        {
            return HoldOutcome.NotPermitted;
        }

        var now = _clock.GetUtcNow();
        var hold = await _holds.GetAsync(holdId, ct).ConfigureAwait(false);
        if (hold is null || hold.Decision is not null || hold.ExpiresAt <= now)
        {
            return HoldOutcome.NotFound;
        }

        var group = await _groups.GetAsync(hold.Fingerprint, ct).ConfigureAwait(false);
        var kind = group?.SignalKind ?? "unknown";

        if (!approve)
        {
            await _holds.DecideAsync(holdId, decidedBy, HoldDecision.Rejected, ct).ConfigureAwait(false);
            await AppendAsync(now, hold.Fingerprint, kind, LedgerEvents.Refused, decidedBy, "hold_rejected", ct: ct).ConfigureAwait(false);
            return HoldOutcome.Rejected;
        }

        if (_sink is null || string.IsNullOrWhiteSpace(_options.Destination) || !_options.Enabled)
        {
            return HoldOutcome.Failed;
        }

        var marker = "<!-- bazaar-issue-fp: " + hold.Fingerprint + " -->";
        var issue = new RenderedIssue(hold.RenderedTitle, hold.RenderedBody, marker, ["bazaar-auto"]);
        if (!_gate.CheckRendered(issue).Passed)
        {
            await AppendAsync(now, hold.Fingerprint, kind, LedgerEvents.Held, _self, HoldReasons.ResidualScan, ct: ct).ConfigureAwait(false);
            return HoldOutcome.Failed;
        }

        var target = new SinkTarget(_sink.SinkId, _options.Destination);
        if (await _refs.GetAsync(hold.Fingerprint, _sink.SinkId, target.Destination, ct).ConfigureAwait(false) is not null)
        {
            // Already filed by another path: the draft is moot.
            await _holds.DecideAsync(holdId, decidedBy, HoldDecision.Approved, ct).ConfigureAwait(false);
            return HoldOutcome.Adopted;
        }

        if (!await IssuePipeline.TakeBudgetAsync(_rates, _options, now, kind, ct).ConfigureAwait(false))
        {
            await AppendAsync(now, hold.Fingerprint, kind, LedgerEvents.Deferred, _self, HoldReasons.RateCap, ct: ct).ConfigureAwait(false);
            return HoldOutcome.Deferred;
        }

        if (_sink.Capabilities.HasFlag(IssueSinkCapabilities.FindByMarker) && await _sink.FindByMarkerAsync(target, marker, ct).ConfigureAwait(false) is { } found)
        {
            await _refs.UpsertAsync(new IssueRef(hold.Fingerprint, _sink.SinkId, target.Destination, found.ExternalId, found.Url, false, null, now), ct).ConfigureAwait(false);
            await AppendAsync(now, hold.Fingerprint, kind, LedgerEvents.DedupedExisting, decidedBy, null, _sink.SinkId, target.Destination, found.ExternalId, found.Url, ct: ct).ConfigureAwait(false);
            await _holds.DecideAsync(holdId, decidedBy, HoldDecision.Approved, ct).ConfigureAwait(false);
            return HoldOutcome.Adopted;
        }

        var result = await _sink.CreateAsync(target, issue, ct).ConfigureAwait(false);
        if (!result.Ok || result.Ref is null)
        {
            await AppendAsync(now, hold.Fingerprint, kind, LedgerEvents.SyncFailed, _self, result.Failure?.Code ?? "unknown", _sink.SinkId, target.Destination, ct: ct).ConfigureAwait(false);
            return HoldOutcome.Failed;
        }

        try
        {
            await AppendAsync(now, hold.Fingerprint, kind, LedgerEvents.Filed, decidedBy, null, _sink.SinkId, target.Destination, result.Ref.ExternalId, result.Ref.Url, IssuePipeline.Hash(issue), ct).ConfigureAwait(false);
        }
        catch (LedgerConflictException)
        {
            // Filed already for this fingerprint, sink and destination: keep the first reference.
        }

        await _refs.UpsertAsync(new IssueRef(hold.Fingerprint, _sink.SinkId, target.Destination, result.Ref.ExternalId, result.Ref.Url, false, null, now), ct).ConfigureAwait(false);
        await _holds.DecideAsync(holdId, decidedBy, HoldDecision.Approved, ct).ConfigureAwait(false);
        return HoldOutcome.Filed;
    }

    private static readonly Principal _self = Principal.Service("issue-filer");

    private ValueTask<LedgerEntry> AppendAsync(DateTimeOffset at, string fingerprint, string kind, string ev, Principal actor, string? reason, string? sinkId = null, string? destination = null, string? externalId = null, string? url = null, byte[]? hash = null, CancellationToken ct = default) =>
        _ledger.AppendAsync(new LedgerAppend(at, fingerprint, kind, "issue-filer", ev, actor, sinkId, destination, externalId, url, null, reason, hash ?? default), ct);
}
