using System.Collections.Concurrent;
using Cdax.Core;
using Cdax.Telemetry.Redaction;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.IssueFiler.Tests;

public class PipelineTests
{
    private static readonly DateTimeOffset _t0 = new(2026, 11, 30, 10, 0, 0, TimeSpan.Zero);
    private static readonly Principal _by = Principal.System("test");

    private static IssueSignal Signal(string fp = "fp1", string? version = "1.2.0", int minute = 0, string summary = "vault is down") =>
        new("kodo.incident", "kodo", fp, new SignalScope("install", "self"), Severity.Error, summary,
            new Dictionary<string, string> { ["probe"] = "vault", ["secret_extra"] = "x" }, version, _t0.AddMinutes(minute));

    private static Rig Make(Action<IssueFilerOptions>? configure = null, ConsentMode? consent = ConsentMode.Auto)
    {
        var options = new IssueFilerOptions { Enabled = true, DefaultMode = ConsentMode.Auto, Destination = "acme/repo" };
        configure?.Invoke(options);
        var rig = new Rig(options);
        if (consent is { } mode)
        {
            rig.Consent.Rows[("install", "self", "kodo.incident", options.SinkId)] = new IssueConsent(new SignalScope("install", "self"), "kodo.incident", options.SinkId, mode, Principal.User("dom"), _t0);
        }

        return rig;
    }

    [Fact]
    public async Task A_disabled_module_refuses_and_calls_nothing()
    {
        var rig = Make(o => o.Enabled = false);

        var result = await rig.Pipeline.SubmitAsync(Signal(), _by, TestContext.Current.CancellationToken);

        Assert.Equal(IntakeOutcome.Refused, result.Outcome);
        Assert.Equal("disabled", result.ReasonCode);
        Assert.Empty(rig.Sink.Calls);
        Assert.Empty(rig.Ledger.Rows);
    }

    [Fact]
    public async Task No_consent_row_holds_the_signal_and_nothing_leaves()
    {
        var rig = Make(consent: null);

        var result = await rig.Pipeline.SubmitAsync(Signal(), _by, TestContext.Current.CancellationToken);

        Assert.Equal("held:consent_off", result.ReasonCode);
        Assert.Empty(rig.Sink.Calls);
        Assert.Equal([LedgerEvents.Received, LedgerEvents.Held], rig.Ledger.Rows.Select(r => r.Event));
    }

    [Fact]
    public async Task The_default_mode_caps_a_more_permissive_consent_row()
    {
        var rig = Make(o => o.DefaultMode = ConsentMode.Off);

        var result = await rig.Pipeline.SubmitAsync(Signal(), _by, TestContext.Current.CancellationToken);

        Assert.Equal("held:consent_off", result.ReasonCode);
        Assert.Empty(rig.Sink.Calls);
    }

    [Fact]
    public async Task A_users_off_is_not_overridden_by_an_install_auto()
    {
        var rig = Make();
        var user = new SignalScope("user", "dom");
        rig.Consent.Rows[("user", "dom", "kodo.incident", rig.Options.SinkId)] = new IssueConsent(user, "kodo.incident", rig.Options.SinkId, ConsentMode.Off, Principal.User("dom"), _t0);

        var result = await rig.Pipeline.SubmitAsync(Signal() with { Scope = user }, _by, TestContext.Current.CancellationToken);

        Assert.Equal("held:consent_off", result.ReasonCode);
        Assert.Empty(rig.Sink.Calls);
    }

    [Fact]
    public async Task Auto_files_once_records_the_ledger_and_the_reference()
    {
        var rig = Make();

        var result = await rig.Pipeline.SubmitAsync(Signal(), _by, TestContext.Current.CancellationToken);

        Assert.Equal(LedgerEvents.Filed, result.ReasonCode);
        Assert.Equal(["find", "create"], rig.Sink.Calls);
        Assert.Equal([LedgerEvents.Received, LedgerEvents.Filed], rig.Ledger.Rows.Select(r => r.Event));
        Assert.Equal("100", (await rig.Refs.GetAsync("fp1", rig.Options.SinkId, "acme/repo", TestContext.Current.CancellationToken))!.ExternalId);
        Assert.DoesNotContain("secret_extra", rig.Sink.LastBody);
    }

    [Fact]
    public async Task A_redundant_delivery_is_a_duplicate_and_a_recurrence_only_counts()
    {
        var rig = Make();
        var ct = TestContext.Current.CancellationToken;
        await rig.Pipeline.SubmitAsync(Signal(), _by, ct);
        rig.Sink.Calls.Clear();

        var same = await rig.Pipeline.SubmitAsync(Signal(), _by, ct);
        var again = await rig.Pipeline.SubmitAsync(Signal(minute: 5), _by, ct);

        Assert.Equal(IntakeOutcome.Duplicate, same.Outcome);
        Assert.Equal("counted", again.ReasonCode);
        Assert.Empty(rig.Sink.Calls);
        Assert.Equal(2, (await rig.Groups.GetAsync("fp1", ct))!.OccurrenceCount);
    }

    [Fact]
    public async Task The_tenth_occurrence_comments_once_a_day()
    {
        var rig = Make();
        var ct = TestContext.Current.CancellationToken;
        for (var i = 0; i < 10; i++)
        {
            await rig.Pipeline.SubmitAsync(Signal(minute: i), _by, ct);
        }

        Assert.Equal(["find", "create", "comment"], rig.Sink.Calls);
        Assert.Contains(rig.Ledger.Rows, r => r.Event == LedgerEvents.Commented);
    }

    [Fact]
    public async Task Ask_mode_creates_a_hold_with_the_redacted_draft_and_sends_nothing()
    {
        var rig = Make(consent: ConsentMode.Ask);

        var result = await rig.Pipeline.SubmitAsync(Signal(), _by, TestContext.Current.CancellationToken);

        Assert.Equal("held:consent_ask", result.ReasonCode);
        var hold = Assert.Single(rig.Holds.Items);
        Assert.Equal(HoldReasons.ConsentAsk, hold.Reason);
        Assert.Empty(rig.Sink.Calls);
    }

    [Fact]
    public async Task The_daily_cap_defers_the_new_group()
    {
        var rig = Make(o => { o.IssuesPerDay = 1; o.PerKindPerHour = 1; });
        var ct = TestContext.Current.CancellationToken;

        await rig.Pipeline.SubmitAsync(Signal("a"), _by, ct);
        var second = await rig.Pipeline.SubmitAsync(Signal("b", minute: 1), _by, ct);

        Assert.Equal("deferred:rate_cap", second.ReasonCode);
        Assert.Equal(IssueGroupStatus.FilingDeferred, (await rig.Groups.GetAsync("b", ct))!.Status);
        Assert.Contains(rig.Ledger.Rows, r => r.Event == LedgerEvents.Deferred);
    }

    [Fact]
    public async Task An_existing_issue_with_the_marker_is_adopted_not_duplicated()
    {
        var rig = Make();
        rig.Sink.Existing = new SinkRef(rig.Options.SinkId, "acme/repo", "77", "https://x/77");

        var result = await rig.Pipeline.SubmitAsync(Signal(), _by, TestContext.Current.CancellationToken);

        Assert.Equal(LedgerEvents.DedupedExisting, result.ReasonCode);
        Assert.DoesNotContain("create", rig.Sink.Calls);
        Assert.Equal("77", (await rig.Refs.GetAsync("fp1", rig.Options.SinkId, "acme/repo", TestContext.Current.CancellationToken))!.ExternalId);
    }

    [Fact]
    public async Task A_recurrence_at_or_above_the_fixed_version_reopens_and_an_older_one_only_counts()
    {
        var rig = Make();
        var ct = TestContext.Current.CancellationToken;
        await rig.Pipeline.SubmitAsync(Signal(version: "1.0.0"), _by, ct);
        var reference = (await rig.Refs.GetAsync("fp1", rig.Options.SinkId, "acme/repo", ct))!;
        await rig.Refs.UpsertAsync(reference with { Closed = true, FixedInVersion = "1.2.0" }, ct);
        rig.Sink.Calls.Clear();

        var older = await rig.Pipeline.SubmitAsync(Signal(version: "1.1.0", minute: 1), _by, ct);
        var newer = await rig.Pipeline.SubmitAsync(Signal(version: "1.2.1", minute: 2), _by, ct);

        Assert.Equal("counted", older.ReasonCode);
        Assert.Equal(LedgerEvents.Reopened, newer.ReasonCode);
        Assert.Equal(["reopen"], rig.Sink.Calls);
        Assert.False((await rig.Refs.GetAsync("fp1", rig.Options.SinkId, "acme/repo", ct))!.Closed);
    }

    [Fact]
    public async Task A_retryable_failure_defers_and_a_permanent_one_holds_the_draft()
    {
        var ct = TestContext.Current.CancellationToken;
        var retry = Make();
        retry.Sink.CreateResult = SinkResult.Fail(new SinkFailure("server_error", "x", true, null));
        var perm = Make();
        perm.Sink.CreateResult = SinkResult.Fail(new SinkFailure("forbidden", "x", false, null));

        var a = await retry.Pipeline.SubmitAsync(Signal(), _by, ct);
        var b = await perm.Pipeline.SubmitAsync(Signal(), _by, ct);

        Assert.Equal("sync_failed", a.ReasonCode);
        Assert.Equal(IssueGroupStatus.FilingDeferred, (await retry.Groups.GetAsync("fp1", ct))!.Status);
        Assert.Equal("held:sink_failed", b.ReasonCode);
        Assert.Equal(HoldReasons.SinkFailed, Assert.Single(perm.Holds.Items).Reason);
    }

    [Fact]
    public async Task A_planted_secret_never_reaches_the_sink_request()
    {
        var rig = Make();
        const string canary = "ghp_abcdefghijklmnopqrstuvwxyz0123456789";

        await rig.Pipeline.SubmitAsync(Signal(summary: "token " + canary + " leaked"), _by, TestContext.Current.CancellationToken);

        Assert.DoesNotContain(canary, rig.Sink.LastBody);
        Assert.DoesNotContain(canary, rig.Sink.LastTitle);
    }

    [Fact]
    public async Task A_bad_signal_is_refused_with_a_ledger_row()
    {
        var rig = Make();

        var result = await rig.Pipeline.SubmitAsync(Signal() with { Summary = new string('x', 5000) }, _by, TestContext.Current.CancellationToken);

        Assert.Equal("size", result.ReasonCode);
        Assert.Equal(LedgerEvents.Refused, Assert.Single(rig.Ledger.Rows).Event);
    }

    [Fact]
    public async Task Sync_records_a_close_and_a_delete_and_leaves_a_failed_read_due()
    {
        var rig = Make();
        var ct = TestContext.Current.CancellationToken;
        foreach (var fp in new[] { "c", "d", "f", "o" })
        {
            await rig.Refs.UpsertAsync(new IssueRef(fp, rig.Options.SinkId, "acme/repo", fp, null, false, null, _t0.AddDays(-1)), ct);
        }

        rig.Sink.States["c"] = new SinkIssueState(false, false, [], _t0);
        rig.Sink.States["d"] = new SinkIssueState(false, true, [], _t0);
        rig.Sink.States["o"] = new SinkIssueState(true, false, [], _t0);
        rig.Sink.StateThrows.Add("f");

        var report = await rig.Sync.RunOnceAsync(ct);

        Assert.Equal(new SyncReport(3, 1, 1, 1, 0), report);
        Assert.True((await rig.Refs.GetAsync("c", rig.Options.SinkId, "acme/repo", ct))!.Closed);
        Assert.False((await rig.Refs.GetAsync("o", rig.Options.SinkId, "acme/repo", ct))!.Closed);
        Assert.Contains(rig.Ledger.Rows, r => r.Event == LedgerEvents.ClosedSeen);
        Assert.Contains(rig.Ledger.Rows, r => r.Event == LedgerEvents.DeletedSeen);
    }

    [Fact]
    public void Validation_refuses_the_documented_bad_combinations()
    {
        Assert.Empty(new IssueFilerOptions().Validate());
        Assert.NotEmpty(new IssueFilerOptions { Enabled = true }.Validate());
        Assert.NotEmpty(new IssueFilerOptions { IssuesPerDay = 3, PerKindPerHour = 5 }.Validate());
        Assert.NotEmpty(new IssueFilerOptions { MaxBodyBytes = 10 }.Validate());
    }

    [Theory]
    [InlineData("1.2.0", "1.2.0", true)]
    [InlineData("1.3.0", "1.2.9", true)]
    [InlineData("1.1.9", "1.2.0", false)]
    [InlineData("v1.2.0-beta+abc", "1.2.0", true)]
    [InlineData("nonsense", "1.0.0", false)]
    public void Version_comparison_is_numeric_and_never_throws(string a, string b, bool expected) =>
        Assert.Equal(expected, IssuePipeline.VersionAtLeast(a, b));

    [Fact]
    public async Task A_person_approving_an_ask_hold_files_it_and_the_hold_is_decided()
    {
        var rig = Make(consent: ConsentMode.Ask);
        var ct = TestContext.Current.CancellationToken;
        await rig.Pipeline.SubmitAsync(Signal(), _by, ct);
        var hold = rig.Holds.Items.Single();

        var outcome = await rig.HoldService.DecideAsync(hold.HoldId, Principal.User("dom"), true, ct);

        Assert.Equal(HoldOutcome.Filed, outcome);
        Assert.Contains("create", rig.Sink.Calls);
        Assert.Contains(rig.Ledger.Rows, r => r.Event == LedgerEvents.Filed && r.Actor.ToString() == "user:dom");
        Assert.NotNull(await rig.Refs.GetAsync("fp1", rig.Options.SinkId, "acme/repo", ct));
        Assert.Single(rig.Holds.Decided);
    }

    [Theory]
    [InlineData("agent:charles")]
    [InlineData("service:issue-filer")]
    [InlineData("system:sync")]
    public async Task Only_a_person_can_decide_a_hold(string decider)
    {
        var rig = Make(consent: ConsentMode.Ask);
        var ct = TestContext.Current.CancellationToken;
        await rig.Pipeline.SubmitAsync(Signal(), _by, ct);

        var outcome = await rig.HoldService.DecideAsync(rig.Holds.Items.Single().HoldId, Principal.Parse(decider), true, ct);

        Assert.Equal(HoldOutcome.NotPermitted, outcome);
        Assert.DoesNotContain("create", rig.Sink.Calls);
        Assert.Empty(rig.Holds.Decided);
    }

    [Fact]
    public async Task Rejecting_sends_nothing_and_a_failed_sink_leaves_the_hold_pending()
    {
        var ct = TestContext.Current.CancellationToken;
        var reject = Make(consent: ConsentMode.Ask);
        await reject.Pipeline.SubmitAsync(Signal(), _by, ct);
        var failing = Make(consent: ConsentMode.Ask);
        await failing.Pipeline.SubmitAsync(Signal(), _by, ct);
        failing.Sink.CreateResult = SinkResult.Fail(new SinkFailure("server_error", "x", true, null));

        var rejected = await reject.HoldService.DecideAsync(reject.Holds.Items.Single().HoldId, Principal.User("dom"), false, ct);
        var failed = await failing.HoldService.DecideAsync(failing.Holds.Items.Single().HoldId, Principal.User("dom"), true, ct);

        Assert.Equal(HoldOutcome.Rejected, rejected);
        Assert.DoesNotContain("create", reject.Sink.Calls);
        Assert.Equal(HoldOutcome.Failed, failed);
        Assert.Empty(failing.Holds.Decided);
    }

    [Fact]
    public async Task An_unknown_or_already_decided_hold_is_not_found()
    {
        var rig = Make(consent: ConsentMode.Ask);
        var ct = TestContext.Current.CancellationToken;
        await rig.Pipeline.SubmitAsync(Signal(), _by, ct);
        var id = rig.Holds.Items.Single().HoldId;
        await rig.HoldService.DecideAsync(id, Principal.User("dom"), true, ct);

        Assert.Equal(HoldOutcome.NotFound, await rig.HoldService.DecideAsync(id, Principal.User("dom"), true, ct));
        Assert.Equal(HoldOutcome.NotFound, await rig.HoldService.DecideAsync(Guid.NewGuid(), Principal.User("dom"), true, ct));
    }

    [Fact]
    public async Task A_cap_defers_an_approval_and_keeps_the_hold()
    {
        var rig = Make(o => { o.IssuesPerDay = 0; o.PerKindPerHour = 0; }, ConsentMode.Ask);
        var ct = TestContext.Current.CancellationToken;
        await rig.Pipeline.SubmitAsync(Signal(), _by, ct);

        var outcome = await rig.HoldService.DecideAsync(rig.Holds.Items.Single().HoldId, Principal.User("dom"), true, ct);

        Assert.Equal(HoldOutcome.Deferred, outcome);
        Assert.Empty(rig.Holds.Decided);
    }

    [Fact]
    public async Task After_ten_sink_failures_new_filings_wait_in_a_hold_and_do_not_reach_the_sink()
    {
        var rig = Make(o => { o.IssuesPerDay = 200; o.PerKindPerHour = 50; });
        var ct = TestContext.Current.CancellationToken;
        rig.Sink.CreateResult = SinkResult.Fail(new SinkFailure("server_error", "x", true, null));
        for (var i = 0; i < 10; i++)
        {
            await rig.Pipeline.SubmitAsync(Signal("f" + i, minute: i), _by, ct);
        }

        rig.Sink.Calls.Clear();
        var result = await rig.Pipeline.SubmitAsync(Signal("late", minute: 11), _by, ct);

        Assert.Equal("held:sink_failed", result.ReasonCode);
        Assert.Empty(rig.Sink.Calls);
        Assert.Equal(HoldReasons.SinkFailed, rig.Holds.Items.Last().Reason);
    }

    [Fact]
    public async Task The_poller_submits_what_sources_return_skips_a_throwing_source_and_does_nothing_when_disabled()
    {
        var ct = TestContext.Current.CancellationToken;
        var intake = new CountingIntake();
        var good = new ListSource(Signal("p1"), Signal("p2", minute: 1));
        var bad = new ThrowingSource();
        var on = new IssueSourcePoller([bad, good], intake, Options.Create(new IssueFilerOptions { Enabled = true }), new FixedClock(_t0));
        var off = new IssueSourcePoller([good], intake, Options.Create(new IssueFilerOptions()), new FixedClock(_t0));

        Assert.Equal(new PollReport(0, 0), await off.RunOnceAsync(ct));
        Assert.Equal(new PollReport(2, 2), await on.RunOnceAsync(ct));
        Assert.Equal(2, intake.Count);
    }

    private sealed class CountingIntake : IIssueSignalIntake
    {
        public int Count { get; private set; }

        public ValueTask<IntakeResult> SubmitAsync(IssueSignal signal, Principal submittedBy, CancellationToken ct)
        {
            Count++;
            return ValueTask.FromResult(new IntakeResult(IntakeOutcome.Accepted));
        }
    }

    private sealed class ListSource(params IssueSignal[] signals) : IIssueSignalSource
    {
        public string SourceId => "list";

        public string SignalKind => "kodo.incident";

        public async IAsyncEnumerable<IssueSignal> PollAsync(DateTimeOffset since, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            await Task.CompletedTask;
            foreach (var s in signals)
            {
                yield return s;
            }
        }
    }

    private sealed class ThrowingSource : IIssueSignalSource
    {
        public string SourceId => "bad";

        public string SignalKind => "x";

        public async IAsyncEnumerable<IssueSignal> PollAsync(DateTimeOffset since, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            await Task.CompletedTask;
            throw new InvalidOperationException("boom");
#pragma warning disable CS0162
            yield break;
#pragma warning restore CS0162
        }
    }

    private sealed class Rig
    {
        public Rig(IssueFilerOptions options)
        {
            Options = options;
            Sink = new FakeSink(options.SinkId);
            var gate = new IssueRedactionGate(new Redactor());
            var clock = new FixedClock(_t0);
            var opts = Microsoft.Extensions.Options.Options.Create(options);
            Pipeline = new IssuePipeline(opts, gate, Ledger, Groups, Refs, Holds, Consent, Rates, [Sink], [new FakeTemplate()], clock);
            Sync = new IssueSyncRunner(opts, Refs, Holds, Rates, Groups, Ledger, [Sink], clock);
            HoldService = new IssueHoldService(opts, gate, Ledger, Holds, Groups, Refs, Rates, [Sink], clock);
        }

        public IssueFilerOptions Options { get; }
        public FakeSink Sink { get; }
        public FakeLedger Ledger { get; } = new();
        public FakeGroups Groups { get; } = new();
        public FakeRefs Refs { get; } = new();
        public FakeHolds Holds { get; } = new();
        public FakeConsent Consent { get; } = new();
        public FakeRates Rates { get; } = new();
        public IssuePipeline Pipeline { get; }
        public IssueSyncRunner Sync { get; }
        public IssueHoldService HoldService { get; }
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class FakeTemplate : IIssueTemplate
    {
        public string SignalKind => "kodo.incident";
        public string TemplateVersion => "t1";
        public IReadOnlySet<string> DeclaredFactKeys { get; } = new HashSet<string> { "probe" };

        public RenderedIssue Render(IssueSignal signal, GroupSummary group, string filedBy) =>
            new("Incident: " + signal.Summary, $"<!-- bazaar-issue-fp: {signal.Fingerprint} -->\n{signal.Summary}\nprobe={signal.Facts.GetValueOrDefault("probe")} count={group.OccurrenceCount} by {filedBy}", $"<!-- bazaar-issue-fp: {signal.Fingerprint} -->", ["bazaar-auto"]);
    }

    private sealed class FakeSink(string id) : IIssueSink
    {
        public List<string> Calls { get; } = [];
        public string LastBody { get; private set; } = string.Empty;
        public string LastTitle { get; private set; } = string.Empty;
        public SinkRef? Existing { get; set; }
        public SinkResult? CreateResult { get; set; }
        public Dictionary<string, SinkIssueState> States { get; } = [];
        public HashSet<string> StateThrows { get; } = [];

        public string SinkId => id;
        public IssueSinkCapabilities Capabilities => (IssueSinkCapabilities)63;

        public ValueTask<SinkResult> CreateAsync(SinkTarget target, RenderedIssue issue, CancellationToken ct)
        {
            Calls.Add("create");
            LastBody = issue.Body;
            LastTitle = issue.Title;
            return ValueTask.FromResult(CreateResult ?? SinkResult.Success(new SinkRef(id, target.Destination, "100", "https://x/100")));
        }

        public ValueTask<SinkResult> CommentAsync(SinkRef issue, string body, CancellationToken ct)
        {
            Calls.Add("comment");
            return ValueTask.FromResult(SinkResult.Success());
        }

        public ValueTask<SinkResult> ReopenAsync(SinkRef issue, string comment, CancellationToken ct)
        {
            Calls.Add("reopen");
            return ValueTask.FromResult(SinkResult.Success());
        }

        public ValueTask<SinkResult> CloseAsync(SinkRef issue, CloseReason reason, string? comment, CancellationToken ct) => ValueTask.FromResult(SinkResult.Success());

        public ValueTask<SinkRef?> FindByMarkerAsync(SinkTarget target, string marker, CancellationToken ct)
        {
            Calls.Add("find");
            return ValueTask.FromResult(Existing);
        }

        public ValueTask<SinkIssueState> ReadStateAsync(SinkRef issue, CancellationToken ct) =>
            StateThrows.Contains(issue.ExternalId) ? throw new HttpRequestException("down") : ValueTask.FromResult(States[issue.ExternalId]);
    }

    private sealed class FakeLedger : IIssueLedgerWriter
    {
        public List<LedgerAppend> Rows { get; } = [];

        public ValueTask<LedgerEntry> AppendAsync(LedgerAppend entry, CancellationToken ct)
        {
            Rows.Add(entry);
            return ValueTask.FromResult(new LedgerEntry(Rows.Count, entry.At, entry.Fingerprint, entry.SignalKind, entry.SourceId, entry.Event, entry.SinkId, entry.Destination, entry.ExternalId, entry.Url, entry.TemplateVersion, entry.Reason, entry.Actor.ToString(), entry.DetailHash, default));
        }
    }

    private sealed class FakeGroups : IIssueGroupStore
    {
        private readonly ConcurrentDictionary<string, IssueGroup> _items = new();

        public ValueTask<IssueGroup?> GetAsync(string fingerprint, CancellationToken ct) => ValueTask.FromResult(_items.GetValueOrDefault(fingerprint));

        public ValueTask<IssueGroup> RecordOccurrenceAsync(IssueSignal s, CancellationToken ct) =>
            ValueTask.FromResult(_items.AddOrUpdate(
                s.Fingerprint,
                _ => new IssueGroup(s.Fingerprint, s.SignalKind, s.Scope, 1, s.ObservedAt, s.ObservedAt, s.Version, s.Version, null, IssueGroupStatus.Open),
                (_, g) => g with { OccurrenceCount = g.OccurrenceCount + 1, LastSeenAt = s.ObservedAt, LastSeenVersion = s.Version }));

        public ValueTask SetStatusAsync(string fingerprint, IssueGroupStatus status, CancellationToken ct)
        {
            _items[fingerprint] = _items[fingerprint] with { Status = status };
            return ValueTask.CompletedTask;
        }

        public ValueTask MarkCommentedAsync(string fingerprint, DateOnly day, CancellationToken ct)
        {
            _items[fingerprint] = _items[fingerprint] with { LastCommentDate = day };
            return ValueTask.CompletedTask;
        }

        public ValueTask<IReadOnlyList<IssueGroup>> ListDeferredAsync(int max, CancellationToken ct) =>
            ValueTask.FromResult<IReadOnlyList<IssueGroup>>([.. _items.Values.Where(g => g.Status == IssueGroupStatus.FilingDeferred).Take(max)]);
    }

    private sealed class FakeRefs : IIssueRefStore
    {
        private readonly ConcurrentDictionary<(string, string, string), IssueRef> _items = new();

        public ValueTask<IssueRef?> GetAsync(string fingerprint, string sinkId, string destination, CancellationToken ct) => ValueTask.FromResult(_items.GetValueOrDefault((fingerprint, sinkId, destination)));

        public ValueTask UpsertAsync(IssueRef reference, CancellationToken ct)
        {
            _items[(reference.Fingerprint, reference.SinkId, reference.Destination)] = reference;
            return ValueTask.CompletedTask;
        }

        public ValueTask<IReadOnlyList<IssueRef>> ListDueForSyncAsync(DateTimeOffset syncedBefore, int max, CancellationToken ct) =>
            ValueTask.FromResult<IReadOnlyList<IssueRef>>([.. _items.Values.Where(r => !r.Closed && r.LastSyncedAt < syncedBefore).Take(max)]);

        public ValueTask UpdateStateAsync(string fingerprint, string sinkId, string destination, bool closed, string? fixedInVersion, DateTimeOffset syncedAt, CancellationToken ct)
        {
            var key = (fingerprint, sinkId, destination);
            _items[key] = _items[key] with { Closed = closed, FixedInVersion = fixedInVersion, LastSyncedAt = syncedAt };
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeHolds : IIssueHoldStore
    {
        public List<IssueHold> Items { get; } = [];
        public List<Guid> Decided { get; } = [];

        public ValueTask CreateAsync(IssueHold hold, CancellationToken ct)
        {
            Items.Add(hold);
            return ValueTask.CompletedTask;
        }

        public ValueTask<IssueHold?> GetAsync(Guid holdId, CancellationToken ct) =>
            ValueTask.FromResult(Items.FirstOrDefault(h => h.HoldId == holdId && !Decided.Contains(h.HoldId)));

        public ValueTask<IReadOnlyList<IssueHold>> ListPendingAsync(DateTimeOffset now, int max, CancellationToken ct) => ValueTask.FromResult<IReadOnlyList<IssueHold>>([.. Items.Where(h => !Decided.Contains(h.HoldId)).Take(max)]);

        public ValueTask<bool> DecideAsync(Guid holdId, Principal decidedBy, HoldDecision decision, CancellationToken ct)
        {
            if (Decided.Contains(holdId))
            {
                return ValueTask.FromResult(false);
            }

            Decided.Add(holdId);
            return ValueTask.FromResult(true);
        }

        public ValueTask<int> ExpireAsync(DateTimeOffset now, CancellationToken ct) => ValueTask.FromResult(0);
    }

    private sealed class FakeConsent : IIssueConsentStore
    {
        public Dictionary<(string, string, string, string), IssueConsent> Rows { get; } = [];

        public ValueTask<IssueConsent?> GetAsync(SignalScope scope, string signalKind, string sinkId, CancellationToken ct) => ValueTask.FromResult(Rows.GetValueOrDefault((scope.Kind, scope.Id, signalKind, sinkId)));

        public ValueTask SetAsync(IssueConsent consent, CancellationToken ct)
        {
            Rows[(consent.Scope.Kind, consent.Scope.Id, consent.SignalKind, consent.SinkId)] = consent;
            return ValueTask.CompletedTask;
        }

        public ValueTask<IReadOnlyList<IssueConsent>> ListAsync(CancellationToken ct) => ValueTask.FromResult<IReadOnlyList<IssueConsent>>([.. Rows.Values]);
    }

    private sealed class FakeRates : IIssueRateStore
    {
        private readonly Dictionary<(string, DateTimeOffset), int> _counts = [];

        public ValueTask<bool> TryTakeAsync(string bucket, DateTimeOffset windowStart, int limit, CancellationToken ct)
        {
            var n = _counts.GetValueOrDefault((bucket, windowStart));
            if (n + 1 > limit)
            {
                return ValueTask.FromResult(false);
            }

            _counts[(bucket, windowStart)] = n + 1;
            return ValueTask.FromResult(true);
        }

        public ValueTask<int> CountAsync(string bucket, DateTimeOffset windowStart, CancellationToken ct) => ValueTask.FromResult(_counts.GetValueOrDefault((bucket, windowStart)));

        public ValueTask<int> PruneAsync(DateTimeOffset before, CancellationToken ct) => ValueTask.FromResult(0);
    }
}
