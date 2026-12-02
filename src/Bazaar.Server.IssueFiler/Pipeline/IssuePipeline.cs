using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Cdax.Core;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.IssueFiler;

/// <summary>
/// The decision pipeline (doc 70 section 6.3): intake, redact, group, consent, rate limit, dedupe, sink call, with a ledger row at each
/// decision. Deterministic given the signal, the stored state, the options and the clock. Nothing leaves while the module is disabled.
/// </summary>
public sealed class IssuePipeline : IIssueSignalIntake
{
    /// <summary>Occurrence counts at which a filed group gets a comment (shared with doc 43).</summary>
    internal static readonly long[] CommentThresholds = [10, 100, 1000];

    private const int _maxSummary = 2000;
    private const int _maxFacts = 50;
    private const int _maxFactText = 1024;
    private const int _maxIdentifier = 256;

    private static readonly Principal _self = Principal.Service("issue-filer");

    private readonly IssueFilerOptions _options;
    private readonly IssueRedactionGate _gate;
    private readonly IIssueLedgerWriter _ledger;
    private readonly IIssueGroupStore _groups;
    private readonly IIssueRefStore _refs;
    private readonly IIssueHoldStore _holds;
    private readonly IIssueConsentStore _consent;
    private readonly IIssueRateStore _rates;
    private readonly Dictionary<string, IIssueSink> _sinks;
    private readonly Dictionary<string, IIssueTemplate> _templates;
    private readonly TimeProvider _clock;
    private readonly IIssueFilerSettingsRefresher? _settings;
    private readonly SinkBreaker _breaker;
    private long _refreshedAtTicks;

    /// <summary>Creates the pipeline.</summary>
    public IssuePipeline(
        IOptions<IssueFilerOptions> options,
        IssueRedactionGate gate,
        IIssueLedgerWriter ledger,
        IIssueGroupStore groups,
        IIssueRefStore refs,
        IIssueHoldStore holds,
        IIssueConsentStore consent,
        IIssueRateStore rates,
        IEnumerable<IIssueSink> sinks,
        IEnumerable<IIssueTemplate> templates,
        TimeProvider? clock = null,
        IIssueFilerSettingsRefresher? settings = null,
        SinkBreaker? breaker = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(sinks);
        ArgumentNullException.ThrowIfNull(templates);
        _settings = settings;
        _breaker = breaker ?? new SinkBreaker(clock);
        _options = options.Value;
        _gate = gate ?? throw new ArgumentNullException(nameof(gate));
        _ledger = ledger ?? throw new ArgumentNullException(nameof(ledger));
        _groups = groups ?? throw new ArgumentNullException(nameof(groups));
        _refs = refs ?? throw new ArgumentNullException(nameof(refs));
        _holds = holds ?? throw new ArgumentNullException(nameof(holds));
        _consent = consent ?? throw new ArgumentNullException(nameof(consent));
        _rates = rates ?? throw new ArgumentNullException(nameof(rates));
        _sinks = sinks.ToDictionary(s => s.SinkId, StringComparer.Ordinal);
        _templates = templates.ToDictionary(t => t.SignalKind, StringComparer.Ordinal);
        _clock = clock ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public async ValueTask<IntakeResult> SubmitAsync(IssueSignal signal, Principal submittedBy, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(signal);
        ArgumentNullException.ThrowIfNull(submittedBy);
        await RefreshSettingsAsync(ct).ConfigureAwait(false);
        if (!_options.Enabled || string.IsNullOrWhiteSpace(_options.Destination))
        {
            return new IntakeResult(IntakeOutcome.Refused, "disabled");
        }

        var now = _clock.GetUtcNow();
        var shape = Validate(signal);
        if (shape is not null)
        {
            await AppendAsync(now, signal, LedgerEvents.Refused, submittedBy, reason: shape, ct: ct).ConfigureAwait(false);
            return new IntakeResult(IntakeOutcome.Refused, shape);
        }

        if (!_templates.TryGetValue(signal.SignalKind, out var template))
        {
            await AppendAsync(now, signal, LedgerEvents.Refused, submittedBy, reason: "no_template", ct: ct).ConfigureAwait(false);
            return new IntakeResult(IntakeOutcome.Refused, "no_template");
        }

        var existing = await _groups.GetAsync(signal.Fingerprint, ct).ConfigureAwait(false);
        if (existing is not null && signal.ObservedAt <= existing.LastSeenAt)
        {
            return new IntakeResult(IntakeOutcome.Duplicate);
        }

        await AppendAsync(now, signal, LedgerEvents.Received, submittedBy, ct: ct).ConfigureAwait(false);

        var gated = _gate.Apply(signal, template.DeclaredFactKeys);
        if (!gated.Passed || gated.Signal is null)
        {
            await AppendAsync(now, signal, LedgerEvents.Held, _self, reason: HoldReasons.ResidualScan, ct: ct).ConfigureAwait(false);
            return new IntakeResult(IntakeOutcome.Accepted, "held:" + HoldReasons.ResidualScan);
        }

        var clean = gated.Signal;
        var group = await _groups.RecordOccurrenceAsync(clean, ct).ConfigureAwait(false);

        var mode = await EffectiveModeAsync(clean, ct).ConfigureAwait(false);
        if (mode == ConsentMode.Off)
        {
            await AppendAsync(now, clean, LedgerEvents.Held, _self, reason: "consent_off", ct: ct).ConfigureAwait(false);
            return new IntakeResult(IntakeOutcome.Accepted, "held:consent_off");
        }

        if (!_sinks.TryGetValue(_options.SinkId, out var sink))
        {
            await AppendAsync(now, clean, LedgerEvents.Held, _self, reason: HoldReasons.NoSink, ct: ct).ConfigureAwait(false);
            return new IntakeResult(IntakeOutcome.Accepted, "held:" + HoldReasons.NoSink);
        }

        var target = new SinkTarget(sink.SinkId, _options.Destination);
        var summary = new GroupSummary(group.OccurrenceCount, group.FirstSeenAt, group.LastSeenAt, group.FirstSeenVersion, group.LastSeenVersion);
        var reference = await _refs.GetAsync(clean.Fingerprint, sink.SinkId, _options.Destination, ct).ConfigureAwait(false);

        if (reference is null)
        {
            return await FileNewAsync(now, clean, group, summary, template, sink, target, mode, ct).ConfigureAwait(false);
        }

        return await FollowUpAsync(now, clean, group, summary, template, sink, target, reference, mode, ct).ConfigureAwait(false);
    }

    private async ValueTask RefreshSettingsAsync(CancellationToken ct)
    {
        if (_settings is null)
        {
            return;
        }

        var now = _clock.GetUtcNow().UtcTicks;
        if (now - Interlocked.Read(ref _refreshedAtTicks) < TimeSpan.FromSeconds(15).Ticks)
        {
            return;
        }

        Interlocked.Exchange(ref _refreshedAtTicks, now);
        await _settings.RefreshAsync(ct).ConfigureAwait(false);
    }

    private static string? Validate(IssueSignal s)
    {
        if (string.IsNullOrWhiteSpace(s.SignalKind) || string.IsNullOrWhiteSpace(s.SourceId) || string.IsNullOrWhiteSpace(s.Fingerprint)
            || string.IsNullOrWhiteSpace(s.Scope.Kind) || string.IsNullOrWhiteSpace(s.Scope.Id) || s.Facts is null)
        {
            return "schema";
        }

        if (s.SignalKind.Length > _maxIdentifier || s.SourceId.Length > _maxIdentifier || s.Fingerprint.Length > _maxIdentifier
            || (s.Version?.Length ?? 0) > _maxIdentifier || (s.Summary?.Length ?? 0) > _maxSummary || s.Facts.Count > _maxFacts
            || s.Facts.Any(f => f.Key.Length > _maxIdentifier || (f.Value?.Length ?? 0) > _maxFactText))
        {
            return "size";
        }

        return null;
    }

    private ValueTask<ConsentMode> EffectiveModeAsync(IssueSignal signal, CancellationToken ct) =>
        ConsentResolution.ResolveAsync(_consent, _options, signal.Scope, signal.SignalKind, ct);

    private async ValueTask<IntakeResult> FileNewAsync(DateTimeOffset now, IssueSignal signal, IssueGroup group, GroupSummary summary, IIssueTemplate template, IIssueSink sink, SinkTarget target, ConsentMode mode, CancellationToken ct)
    {
        var issue = Render(template, signal, summary);
        var checkedIssue = _gate.CheckRendered(issue);
        if (!checkedIssue.Passed || Encoding.UTF8.GetByteCount(issue.Body) > _options.MaxBodyBytes)
        {
            var reason = checkedIssue.Passed ? "body_size" : HoldReasons.ResidualScan;
            await AppendAsync(now, signal, LedgerEvents.Held, _self, reason: reason, ct: ct).ConfigureAwait(false);
            return new IntakeResult(IntakeOutcome.Accepted, "held:" + reason);
        }

        if (mode == ConsentMode.Ask)
        {
            await _holds.CreateAsync(new IssueHold(Guid.NewGuid(), signal.Fingerprint, HoldReasons.ConsentAsk, issue.Title, issue.Body, now, now.AddDays(_options.HoldRetentionDays), null, null), ct).ConfigureAwait(false);
            await AppendAsync(now, signal, LedgerEvents.Held, _self, reason: HoldReasons.ConsentAsk, hash: Hash(issue), ct: ct).ConfigureAwait(false);
            return new IntakeResult(IntakeOutcome.Accepted, "held:" + HoldReasons.ConsentAsk);
        }

        if (_breaker.IsOpen(sink.SinkId))
        {
            await _holds.CreateAsync(new IssueHold(Guid.NewGuid(), signal.Fingerprint, HoldReasons.SinkFailed, issue.Title, issue.Body, now, now.AddDays(_options.HoldRetentionDays), null, null), ct).ConfigureAwait(false);
            await AppendAsync(now, signal, LedgerEvents.Held, _self, sink.SinkId, target.Destination, reason: HoldReasons.SinkFailed, hash: Hash(issue), ct: ct).ConfigureAwait(false);
            return new IntakeResult(IntakeOutcome.Accepted, "held:" + HoldReasons.SinkFailed);
        }

        if (!await TakeBudgetAsync(_rates, _options, now, signal.SignalKind, ct).ConfigureAwait(false))
        {
            await _groups.SetStatusAsync(signal.Fingerprint, IssueGroupStatus.FilingDeferred, ct).ConfigureAwait(false);
            await AppendAsync(now, signal, LedgerEvents.Deferred, _self, reason: HoldReasons.RateCap, ct: ct).ConfigureAwait(false);
            return new IntakeResult(IntakeOutcome.Accepted, "deferred:" + HoldReasons.RateCap);
        }

        if (sink.Capabilities.HasFlag(IssueSinkCapabilities.FindByMarker))
        {
            var found = await sink.FindByMarkerAsync(target, issue.Marker, ct).ConfigureAwait(false);
            if (found is not null)
            {
                await _refs.UpsertAsync(new IssueRef(signal.Fingerprint, sink.SinkId, target.Destination, found.ExternalId, found.Url, false, null, now), ct).ConfigureAwait(false);
                await AppendAsync(now, signal, LedgerEvents.DedupedExisting, _self, sink.SinkId, target.Destination, found.ExternalId, found.Url, template.TemplateVersion, ct: ct).ConfigureAwait(false);
                return new IntakeResult(IntakeOutcome.Accepted, LedgerEvents.DedupedExisting);
            }
        }

        var result = await sink.CreateAsync(target, issue, ct).ConfigureAwait(false);
        if (!result.Ok || result.Ref is null)
        {
            return await SinkFailedAsync(now, signal, issue, template, sink, target, result, ct).ConfigureAwait(false);
        }

        try
        {
            await AppendAsync(now, signal, LedgerEvents.Filed, _self, sink.SinkId, target.Destination, result.Ref.ExternalId, result.Ref.Url, template.TemplateVersion, hash: Hash(issue), ct: ct).ConfigureAwait(false);
        }
        catch (LedgerConflictException)
        {
            // Filed already for this fingerprint, sink and destination: keep the first reference.
            return new IntakeResult(IntakeOutcome.Accepted, "already_filed");
        }

        await _refs.UpsertAsync(new IssueRef(signal.Fingerprint, sink.SinkId, target.Destination, result.Ref.ExternalId, result.Ref.Url, false, null, now), ct).ConfigureAwait(false);
        await _groups.SetStatusAsync(signal.Fingerprint, IssueGroupStatus.Open, ct).ConfigureAwait(false);
        return new IntakeResult(IntakeOutcome.Accepted, LedgerEvents.Filed);
    }

    private async ValueTask<IntakeResult> FollowUpAsync(DateTimeOffset now, IssueSignal signal, IssueGroup group, GroupSummary summary, IIssueTemplate template, IIssueSink sink, SinkTarget target, IssueRef reference, ConsentMode mode, CancellationToken ct)
    {
        if (mode != ConsentMode.Auto)
        {
            return new IntakeResult(IntakeOutcome.Accepted, "counted");
        }

        if (_breaker.IsOpen(sink.SinkId))
        {
            return new IntakeResult(IntakeOutcome.Accepted, "counted");
        }

        var sinkRef = new SinkRef(reference.SinkId, reference.Destination, reference.ExternalId, reference.Url);
        var day = DateOnly.FromDateTime(now.UtcDateTime);

        if (reference.Closed)
        {
            if (!ShouldReopen(signal, reference, now))
            {
                return new IntakeResult(IntakeOutcome.Accepted, "counted");
            }

            if (!sink.Capabilities.HasFlag(IssueSinkCapabilities.Reopen))
            {
                return new IntakeResult(IntakeOutcome.Accepted, "counted");
            }

            var text = $"Seen again{(signal.Version is null ? string.Empty : " in " + signal.Version)}; it was fixed in {reference.FixedInVersion ?? "an unknown version"}. Count so far: {summary.OccurrenceCount.ToString(CultureInfo.InvariantCulture)}.";
            var reopened = await sink.ReopenAsync(sinkRef, text, ct).ConfigureAwait(false);
            if (reopened.Ok)
            {
                await _refs.UpsertAsync(reference with { Closed = false, FixedInVersion = null, LastSyncedAt = now }, ct).ConfigureAwait(false);
                await _groups.MarkCommentedAsync(signal.Fingerprint, day, ct).ConfigureAwait(false);
                await AppendAsync(now, signal, LedgerEvents.Reopened, _self, sink.SinkId, reference.Destination, reference.ExternalId, reference.Url, template.TemplateVersion, ct: ct).ConfigureAwait(false);
                return new IntakeResult(IntakeOutcome.Accepted, LedgerEvents.Reopened);
            }

            return await FollowUpFailedAsync(now, signal, group, summary, template, sink, target, reopened, mode, ct).ConfigureAwait(false);
        }

        if (!CommentDue(group, day) || !sink.Capabilities.HasFlag(IssueSinkCapabilities.Comment))
        {
            return new IntakeResult(IntakeOutcome.Accepted, "counted");
        }

        var comment = $"Seen {summary.OccurrenceCount.ToString(CultureInfo.InvariantCulture)} times now; first at {summary.FirstSeenAt:O}, latest at {summary.LastSeenAt:O}.";
        var commented = await sink.CommentAsync(sinkRef, comment, ct).ConfigureAwait(false);
        if (commented.Ok)
        {
            await _groups.MarkCommentedAsync(signal.Fingerprint, day, ct).ConfigureAwait(false);
            await AppendAsync(now, signal, LedgerEvents.Commented, _self, sink.SinkId, reference.Destination, reference.ExternalId, reference.Url, template.TemplateVersion, hash: Sha(comment), ct: ct).ConfigureAwait(false);
            return new IntakeResult(IntakeOutcome.Accepted, LedgerEvents.Commented);
        }

        return await FollowUpFailedAsync(now, signal, group, summary, template, sink, target, commented, mode, ct).ConfigureAwait(false);
    }

    private async ValueTask<IntakeResult> FollowUpFailedAsync(DateTimeOffset now, IssueSignal signal, IssueGroup group, GroupSummary summary, IIssueTemplate template, IIssueSink sink, SinkTarget target, SinkResult failed, ConsentMode mode, CancellationToken ct)
    {
        if (failed.Failure is { Code: "not_found" })
        {
            // The issue was deleted by hand: file a fresh one and record the new reference (doc 70 section 6.7).
            await AppendAsync(now, signal, LedgerEvents.DeletedSeen, _self, sink.SinkId, target.Destination, reason: "not_found", ct: ct).ConfigureAwait(false);
            return await RefileAfterDeleteAsync(now, signal, summary, template, sink, target, ct).ConfigureAwait(false);
        }

        _breaker.RecordFailure(sink.SinkId);
        await AppendAsync(now, signal, LedgerEvents.SyncFailed, _self, sink.SinkId, target.Destination, reason: failed.Failure?.Code ?? "unknown", ct: ct).ConfigureAwait(false);
        return new IntakeResult(IntakeOutcome.Accepted, "sync_failed");
    }

    private async ValueTask<IntakeResult> RefileAfterDeleteAsync(DateTimeOffset now, IssueSignal signal, GroupSummary summary, IIssueTemplate template, IIssueSink sink, SinkTarget target, CancellationToken ct)
    {
        var issue = Render(template, signal, summary);
        if (!_gate.CheckRendered(issue).Passed || !await TakeBudgetAsync(_rates, _options, now, signal.SignalKind, ct).ConfigureAwait(false))
        {
            return new IntakeResult(IntakeOutcome.Accepted, "deferred:" + HoldReasons.RateCap);
        }

        var result = await sink.CreateAsync(target, issue, ct).ConfigureAwait(false);
        if (!result.Ok || result.Ref is null)
        {
            return await SinkFailedAsync(now, signal, issue, template, sink, target, result, ct).ConfigureAwait(false);
        }

        await _refs.UpsertAsync(new IssueRef(signal.Fingerprint, sink.SinkId, target.Destination, result.Ref.ExternalId, result.Ref.Url, false, null, now), ct).ConfigureAwait(false);
        await AppendAsync(now, signal, LedgerEvents.DedupedExisting, _self, sink.SinkId, target.Destination, result.Ref.ExternalId, result.Ref.Url, template.TemplateVersion, reason: "refiled_after_delete", hash: Hash(issue), ct: ct).ConfigureAwait(false);
        return new IntakeResult(IntakeOutcome.Accepted, "refiled");
    }

    private async ValueTask<IntakeResult> SinkFailedAsync(DateTimeOffset now, IssueSignal signal, RenderedIssue issue, IIssueTemplate template, IIssueSink sink, SinkTarget target, SinkResult result, CancellationToken ct)
    {
        var code = result.Failure?.Code ?? "unknown";
        _breaker.RecordFailure(sink.SinkId);
        await AppendAsync(now, signal, LedgerEvents.SyncFailed, _self, sink.SinkId, target.Destination, reason: code, ct: ct).ConfigureAwait(false);
        if (result.Failure is { Retryable: true })
        {
            await _groups.SetStatusAsync(signal.Fingerprint, IssueGroupStatus.FilingDeferred, ct).ConfigureAwait(false);
            return new IntakeResult(IntakeOutcome.Accepted, "sync_failed");
        }

        await _holds.CreateAsync(new IssueHold(Guid.NewGuid(), signal.Fingerprint, HoldReasons.SinkFailed, issue.Title, issue.Body, now, now.AddDays(_options.HoldRetentionDays), null, null), ct).ConfigureAwait(false);
        await AppendAsync(now, signal, LedgerEvents.Held, _self, sink.SinkId, target.Destination, reason: HoldReasons.SinkFailed, templateVersion: template.TemplateVersion, ct: ct).ConfigureAwait(false);
        return new IntakeResult(IntakeOutcome.Accepted, "held:" + HoldReasons.SinkFailed);
    }

    private RenderedIssue Render(IIssueTemplate template, IssueSignal signal, GroupSummary summary) => template.Render(signal, summary, _options.FiledBy);

    private bool ShouldReopen(IssueSignal signal, IssueRef reference, DateTimeOffset now)
    {
        if (signal.Version is not null && reference.FixedInVersion is not null)
        {
            return VersionAtLeast(signal.Version, reference.FixedInVersion);
        }

        if (signal.Version is not null && reference.FixedInVersion is null)
        {
            return false;
        }

        return _options.ReopenVersionless && signal.ObservedAt >= reference.LastSyncedAt.AddMinutes(_options.ReopenQuietMinutes);
    }

    private static bool CommentDue(IssueGroup group, DateOnly today)
    {
        if (group.LastCommentDate == today)
        {
            return false;
        }

        var before = group.OccurrenceCount - 1;
        return CommentThresholds.Any(t => before < t && group.OccurrenceCount >= t);
    }

    /// <summary>Compares dotted numeric versions, ignoring any pre-release or build suffix. Unparseable input never reopens.</summary>
    internal static bool VersionAtLeast(string candidate, string floor)
    {
        return TryCore(candidate, out var a) && TryCore(floor, out var b) && a >= b;

        static bool TryCore(string text, out Version version)
        {
            var core = text.AsSpan().TrimStart('v');
            var cut = core.IndexOfAny('-', '+');
            if (cut >= 0)
            {
                core = core[..cut];
            }

            return Version.TryParse(core, out version!);
        }
    }

    internal static async ValueTask<bool> TakeBudgetAsync(IIssueRateStore rates, IssueFilerOptions options, DateTimeOffset now, string kind, CancellationToken ct)
    {
        var utc = now.UtcDateTime;
        var dayStart = new DateTimeOffset(utc.Year, utc.Month, utc.Day, 0, 0, 0, TimeSpan.Zero);
        var hourStart = new DateTimeOffset(utc.Year, utc.Month, utc.Day, utc.Hour, 0, 0, TimeSpan.Zero);
        var hourBucket = "kind:" + kind;
        if (await rates.CountAsync("day", dayStart, ct).ConfigureAwait(false) >= options.IssuesPerDay
            || await rates.CountAsync(hourBucket, hourStart, ct).ConfigureAwait(false) >= options.PerKindPerHour)
        {
            return false;
        }

        return await rates.TryTakeAsync(hourBucket, hourStart, options.PerKindPerHour, ct).ConfigureAwait(false)
            && await rates.TryTakeAsync("day", dayStart, options.IssuesPerDay, ct).ConfigureAwait(false);
    }

    internal static byte[] Hash(RenderedIssue issue) => Sha(issue.Title + "\n" + issue.Body);

    private static byte[] Sha(string text) => SHA256.HashData(Encoding.UTF8.GetBytes(text));

    private ValueTask<LedgerEntry> AppendAsync(DateTimeOffset at, IssueSignal signal, string ev, Principal actor, string? sinkId = null, string? destination = null, string? externalId = null, string? url = null, string? templateVersion = null, string? reason = null, byte[]? hash = null, CancellationToken ct = default) =>
        _ledger.AppendAsync(new LedgerAppend(at, signal.Fingerprint, signal.SignalKind, signal.SourceId, ev, actor, sinkId, destination, externalId, url, templateVersion, reason, hash ?? default), ct);
}
