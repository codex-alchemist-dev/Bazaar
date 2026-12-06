using Bazaar.Server.Diagnostics;
using Bazaar.Server.IssueFiler.Sources.Crash;
using Cdax.Core;
using Cdax.Telemetry.Grouping;
using Cdax.Telemetry.Redaction;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.IssueFiler.Sources.Crash.Tests;

public class CrashFilerTests
{
    private static readonly IssueText _issue = new("E1 BoomException", "<!-- bazaar-crash-fp: fp9 -->\n\nbody");

    private static (IssueFilerCrashIssueFiler Filer, Sink Sink, Ledger Ledger, Refs Refs) Make(bool crash = true, ConsentMode? consent = ConsentMode.Auto, Action<IssueFilerOptions>? configure = null)
    {
        var options = new IssueFilerOptions { Enabled = true, CrashSourceEnabled = crash, DefaultMode = ConsentMode.Auto, Destination = "acme/repo" };
        configure?.Invoke(options);
        var sink = new Sink(options.SinkId);
        var ledger = new Ledger();
        var refs = new Refs();
        var consents = new Consents();
        if (consent is { } mode)
        {
            consents.Row = new IssueConsent(new SignalScope("install", "self"), "crash", options.SinkId, mode, Principal.User("dom"), DateTimeOffset.UnixEpoch);
        }

        return (new IssueFilerCrashIssueFiler(Options.Create(options), new IssueRedactionGate(new Redactor()), ledger, consents, refs, [sink]), sink, ledger, refs);
    }

    [Fact]
    public async Task Create_sends_through_the_sink_records_the_ledger_and_returns_the_number()
    {
        var (filer, sink, ledger, refs) = Make();

        var number = await filer.CreateIssueAsync(_issue, TestContext.Current.CancellationToken);

        Assert.Equal(55, number);
        Assert.Equal("fp9", ledger.Rows.Single().Fingerprint);
        Assert.Equal(LedgerEvents.Filed, ledger.Rows.Single().Event);
        Assert.Equal("<!-- bazaar-crash-fp: fp9 -->", sink.LastMarker);
        Assert.NotNull(refs.Last);
    }

    [Theory]
    [InlineData(false, ConsentMode.Auto)]
    [InlineData(true, null)]
    [InlineData(true, ConsentMode.Ask)]
    public async Task Off_or_no_auto_consent_sends_nothing_and_throws(bool crash, ConsentMode? consent)
    {
        var (filer, sink, _, _) = Make(crash, consent);

        await Assert.ThrowsAsync<IssueFilerSinkException>(async () => await filer.CreateIssueAsync(_issue, TestContext.Current.CancellationToken));

        Assert.Equal(0, sink.Calls);
        Assert.Equal(crash, filer.Active);
    }

    [Fact]
    public async Task A_secret_in_the_text_is_held_and_never_sent()
    {
        var (filer, sink, ledger, _) = Make();
        var bad = new IssueText("t", "<!-- bazaar-crash-fp: fp9 -->\ntoken ghp_abcdefghijklmnopqrstuvwxyz0123456789");

        var ex = await Assert.ThrowsAsync<IssueFilerSinkException>(async () => await filer.CreateIssueAsync(bad, TestContext.Current.CancellationToken));

        Assert.Equal("residual_scan", ex.Code);
        Assert.Equal(0, sink.Calls);
        Assert.Equal(LedgerEvents.Held, ledger.Rows.Single().Event);
    }

    [Fact]
    public async Task Comment_and_reopen_are_recorded_and_a_deleted_issue_is_reported_as_not_found()
    {
        var (filer, sink, ledger, _) = Make();
        var ct = TestContext.Current.CancellationToken;

        await filer.CommentAsync(7, "again", ct);
        await filer.ReopenAsync(7, "back", ct);
        sink.Next = SinkResult.Fail(new SinkFailure("not_found", "x", false, null));

        await Assert.ThrowsAsync<CrashIssueNotFoundException>(async () => await filer.CommentAsync(7, "x", ct));
        Assert.Equal([LedgerEvents.Commented, LedgerEvents.Reopened, LedgerEvents.DeletedSeen], ledger.Rows.Select(r => r.Event));
    }

    [Fact]
    public async Task A_sink_failure_throws_so_the_outbox_retries()
    {
        var (filer, sink, ledger, _) = Make();
        sink.Next = SinkResult.Fail(new SinkFailure("server_error", "x", true, null));

        var ex = await Assert.ThrowsAsync<IssueFilerSinkException>(async () => await filer.CreateIssueAsync(_issue, TestContext.Current.CancellationToken));

        Assert.Equal("server_error", ex.Code);
        Assert.Equal(LedgerEvents.SyncFailed, ledger.Rows.Single().Event);
    }

    private sealed class Sink(string id) : IIssueSink
    {
        public int Calls { get; private set; }
        public string LastMarker { get; private set; } = string.Empty;
        public SinkResult? Next { get; set; }
        public string SinkId => id;
        public IssueSinkCapabilities Capabilities => (IssueSinkCapabilities)63;

        public ValueTask<SinkResult> CreateAsync(SinkTarget target, RenderedIssue issue, CancellationToken ct)
        {
            Calls++;
            LastMarker = issue.Marker;
            return ValueTask.FromResult(Next ?? SinkResult.Success(new SinkRef(id, target.Destination, "55", null)));
        }

        public ValueTask<SinkResult> CommentAsync(SinkRef issue, string body, CancellationToken ct) => Done();

        public ValueTask<SinkResult> ReopenAsync(SinkRef issue, string comment, CancellationToken ct) => Done();

        public ValueTask<SinkResult> CloseAsync(SinkRef issue, CloseReason reason, string? comment, CancellationToken ct) => Done();

        public ValueTask<SinkRef?> FindByMarkerAsync(SinkTarget target, string marker, CancellationToken ct) => ValueTask.FromResult<SinkRef?>(null);

        public ValueTask<SinkIssueState> ReadStateAsync(SinkRef issue, CancellationToken ct) => throw new NotSupportedException();

        private ValueTask<SinkResult> Done()
        {
            Calls++;
            var result = Next ?? SinkResult.Success();
            Next = null;
            return ValueTask.FromResult(result);
        }
    }

    private sealed class Ledger : IIssueLedgerWriter
    {
        public List<LedgerAppend> Rows { get; } = [];

        public ValueTask<LedgerEntry> AppendAsync(LedgerAppend entry, CancellationToken ct)
        {
            Rows.Add(entry);
            return ValueTask.FromResult(new LedgerEntry(Rows.Count, entry.At, entry.Fingerprint, entry.SignalKind, entry.SourceId, entry.Event, entry.SinkId, entry.Destination, entry.ExternalId, entry.Url, entry.TemplateVersion, entry.Reason, entry.Actor.ToString(), entry.DetailHash, default));
        }
    }

    private sealed class Refs : IIssueRefStore
    {
        public IssueRef? Last { get; private set; }

        public ValueTask<IssueRef?> GetAsync(string fingerprint, string sinkId, string destination, CancellationToken ct) => ValueTask.FromResult(Last);

        public ValueTask UpsertAsync(IssueRef reference, CancellationToken ct)
        {
            Last = reference;
            return ValueTask.CompletedTask;
        }

        public ValueTask<IReadOnlyList<IssueRef>> ListDueForSyncAsync(DateTimeOffset syncedBefore, int max, CancellationToken ct) => ValueTask.FromResult<IReadOnlyList<IssueRef>>([]);

        public ValueTask UpdateStateAsync(string fingerprint, string sinkId, string destination, bool closed, string? fixedInVersion, DateTimeOffset syncedAt, CancellationToken ct) => ValueTask.CompletedTask;
    }

    private sealed class Consents : IIssueConsentStore
    {
        public IssueConsent? Row { get; set; }

        public ValueTask<IssueConsent?> GetAsync(SignalScope scope, string signalKind, string sinkId, CancellationToken ct) =>
            ValueTask.FromResult(Row is not null && Row.Scope == scope && Row.SignalKind == signalKind ? Row : null);

        public ValueTask SetAsync(IssueConsent consent, CancellationToken ct) => ValueTask.CompletedTask;

        public ValueTask<IReadOnlyList<IssueConsent>> ListAsync(CancellationToken ct) => ValueTask.FromResult<IReadOnlyList<IssueConsent>>([]);
    }
}
