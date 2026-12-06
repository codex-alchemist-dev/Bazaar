using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Bazaar.Server.Diagnostics;
using Cdax.Core;
using Cdax.Telemetry.Grouping;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.IssueFiler.Sources.Crash;

/// <summary>
/// The crash source (doc 70 sections 10 and 13). Doc 43 still groups crashes and decides what to file, comment on or reopen; this carries
/// those decisions out through the Issue Filer: enabled and consent checks, the redaction gate on the rendered text, the sink, a ledger row
/// for each act and the issue reference. It replaces the inline GitHub filer only while <c>issuefiler.source.crash.enabled</c> is on.
/// Anything that cannot be sent throws, so doc 43's outbox retries and then parks the row.
/// </summary>
public sealed class IssueFilerCrashIssueFiler : IExternalCrashIssueFiler
{
    /// <summary>The signal kind of crash groups.</summary>
    public const string SignalKind = "crash";

    /// <summary>The source id recorded in the ledger.</summary>
    public const string SourceId = "issue-filer-source-crash";

    private const string _template = "crash-1";
    private const string _marker = "<!-- bazaar-crash-fp: ";
    private static readonly Principal _self = Principal.Service("issue-filer");

    private readonly IssueFilerOptions _options;
    private readonly IssueRedactionGate _gate;
    private readonly IIssueLedgerWriter _ledger;
    private readonly IIssueConsentStore _consent;
    private readonly IIssueRefStore _refs;
    private readonly IIssueSink? _sink;
    private readonly TimeProvider _clock;

    /// <summary>Creates the filer.</summary>
    public IssueFilerCrashIssueFiler(
        IOptions<IssueFilerOptions> options,
        IssueRedactionGate gate,
        IIssueLedgerWriter ledger,
        IIssueConsentStore consent,
        IIssueRefStore refs,
        IEnumerable<IIssueSink> sinks,
        TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(sinks);
        _options = options.Value;
        _gate = gate ?? throw new ArgumentNullException(nameof(gate));
        _ledger = ledger ?? throw new ArgumentNullException(nameof(ledger));
        _consent = consent ?? throw new ArgumentNullException(nameof(consent));
        _refs = refs ?? throw new ArgumentNullException(nameof(refs));
        _sink = sinks.FirstOrDefault(s => string.Equals(s.SinkId, _options.SinkId, StringComparison.Ordinal));
        _clock = clock ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public bool Active => _options.Enabled && _options.CrashSourceEnabled;

    /// <inheritdoc />
    public async Task<int> CreateIssueAsync(IssueText issue, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(issue);
        var fingerprint = FingerprintOf(issue.Body);
        var rendered = new RenderedIssue(issue.Title, issue.Body, MarkerLine(issue.Body), ["bazaar-auto"]);
        var now = _clock.GetUtcNow();
        var (sink, target) = await PermitAsync(now, fingerprint, rendered, ct).ConfigureAwait(false);

        var result = await sink.CreateAsync(target, rendered, ct).ConfigureAwait(false);
        if (!result.Ok || result.Ref is null)
        {
            await AppendAsync(now, fingerprint, LedgerEvents.SyncFailed, sink.SinkId, target.Destination, null, null, result.Failure?.Code ?? "unknown", null, ct).ConfigureAwait(false);
            throw new IssueFilerSinkException(result.Failure?.Code ?? "unknown");
        }

        await AppendAsync(now, fingerprint, LedgerEvents.Filed, sink.SinkId, target.Destination, result.Ref.ExternalId, result.Ref.Url, null, Sha(rendered.Title + "\n" + rendered.Body), ct).ConfigureAwait(false);
        await _refs.UpsertAsync(new IssueRef(fingerprint, sink.SinkId, target.Destination, result.Ref.ExternalId, result.Ref.Url, false, null, now), ct).ConfigureAwait(false);
        return Number(result.Ref.ExternalId);
    }

    /// <inheritdoc />
    public async Task CommentAsync(int issueNumber, string text, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        var now = _clock.GetUtcNow();
        var id = issueNumber.ToString(CultureInfo.InvariantCulture);
        var fingerprint = "issue:" + id;
        var (sink, target) = await PermitAsync(now, fingerprint, new RenderedIssue("comment", text, string.Empty, []), ct).ConfigureAwait(false);
        var result = await sink.CommentAsync(new SinkRef(sink.SinkId, target.Destination, id, null), text, ct).ConfigureAwait(false);
        await FinishAsync(now, fingerprint, LedgerEvents.Commented, sink, target, id, text, result, issueNumber, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task ReopenAsync(int issueNumber, string text, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        var now = _clock.GetUtcNow();
        var id = issueNumber.ToString(CultureInfo.InvariantCulture);
        var fingerprint = "issue:" + id;
        var (sink, target) = await PermitAsync(now, fingerprint, new RenderedIssue("reopen", text, string.Empty, []), ct).ConfigureAwait(false);
        var result = await sink.ReopenAsync(new SinkRef(sink.SinkId, target.Destination, id, null), text, ct).ConfigureAwait(false);
        await FinishAsync(now, fingerprint, LedgerEvents.Reopened, sink, target, id, text, result, issueNumber, ct).ConfigureAwait(false);
    }

    private async Task FinishAsync(DateTimeOffset now, string fingerprint, string ev, IIssueSink sink, SinkTarget target, string id, string text, SinkResult result, int number, CancellationToken ct)
    {
        if (result.Ok)
        {
            await AppendAsync(now, fingerprint, ev, sink.SinkId, target.Destination, id, null, null, Sha(text), ct).ConfigureAwait(false);
            return;
        }

        var code = result.Failure?.Code ?? "unknown";
        if (code == "not_found")
        {
            await AppendAsync(now, fingerprint, LedgerEvents.DeletedSeen, sink.SinkId, target.Destination, id, null, code, null, ct).ConfigureAwait(false);
            throw new CrashIssueNotFoundException(number);
        }

        await AppendAsync(now, fingerprint, LedgerEvents.SyncFailed, sink.SinkId, target.Destination, id, null, code, null, ct).ConfigureAwait(false);
        throw new IssueFilerSinkException(code);
    }

    private async Task<(IIssueSink Sink, SinkTarget Target)> PermitAsync(DateTimeOffset now, string fingerprint, RenderedIssue text, CancellationToken ct)
    {
        if (!Active || string.IsNullOrWhiteSpace(_options.Destination) || _sink is null)
        {
            throw new IssueFilerSinkException("not_configured");
        }

        var mode = await ConsentResolution.ResolveAsync(_consent, _options, new SignalScope("install", _options.InstallScopeId), SignalKind, ct).ConfigureAwait(false);
        if (mode != ConsentMode.Auto)
        {
            await AppendAsync(now, fingerprint, LedgerEvents.Held, null, null, null, null, mode == ConsentMode.Off ? "consent_off" : HoldReasons.ConsentAsk, null, ct).ConfigureAwait(false);
            throw new IssueFilerSinkException(mode == ConsentMode.Off ? "consent_off" : HoldReasons.ConsentAsk);
        }

        if (!_gate.CheckRendered(text).Passed)
        {
            await AppendAsync(now, fingerprint, LedgerEvents.Held, null, null, null, null, HoldReasons.ResidualScan, null, ct).ConfigureAwait(false);
            throw new IssueFilerSinkException(HoldReasons.ResidualScan);
        }

        return (_sink, new SinkTarget(_sink.SinkId, _options.Destination));
    }

    private ValueTask<LedgerEntry> AppendAsync(DateTimeOffset at, string fingerprint, string ev, string? sinkId, string? destination, string? externalId, string? url, string? reason, byte[]? hash, CancellationToken ct) =>
        _ledger.AppendAsync(new LedgerAppend(at, fingerprint, SignalKind, SourceId, ev, _self, sinkId, destination, externalId, url, _template, reason, hash ?? default), ct);

    private static string MarkerLine(string body)
    {
        var end = body.IndexOf('\n', StringComparison.Ordinal);
        var line = end < 0 ? body : body[..end];
        return line.StartsWith(_marker, StringComparison.Ordinal) ? line : string.Empty;
    }

    private static string FingerprintOf(string body)
    {
        var line = MarkerLine(body);
        return line.Length == 0 ? "crash:unknown" : line[_marker.Length..].Replace(" -->", string.Empty, StringComparison.Ordinal);
    }

    private static int Number(string externalId) =>
        int.TryParse(externalId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : throw new IssueFilerSinkException("bad_reference");

    private static byte[] Sha(string text) => SHA256.HashData(Encoding.UTF8.GetBytes(text));
}

/// <summary>Crash filing could not go out: the module is off, consent is not auto, the gate held the text, or the sink failed. The code says which.</summary>
public sealed class IssueFilerSinkException : Exception
{
    /// <summary>Creates the exception.</summary>
    public IssueFilerSinkException(string code)
        : base("Issue filer did not send the crash text: " + code)
    {
        Code = code;
    }

    /// <summary>The machine code.</summary>
    public string Code { get; }
}
