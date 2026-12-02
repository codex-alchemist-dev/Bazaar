using Bazaar.Server.Agents.LoopGuard;
using Bazaar.Server.IssueFiler.Sources.LoopGuard;
using Cdax.Core;
using Cdax.Telemetry.Redaction;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.IssueFiler.Sources.LoopGuard.Tests;

public class LoopGuardTests
{
    private static readonly DateTimeOffset _t = new(2026, 11, 30, 10, 0, 0, TimeSpan.Zero);
    private static readonly SignalScope _scope = new("install", "self");

    private static GuardVerdict Trip() =>
        GuardVerdict.Trip(GuardKind.PingPong, "charles and tessa keep quoting the secret plan in gc-42", ["charles", "tessa"]);

    [Fact]
    public void A_trip_becomes_an_aggregated_signal_with_no_identity()
    {
        var signal = LoopGuardIssue.ToSignal(Trip(), "1.4.0", "pp-7", _scope, _t)!;

        Assert.Equal("loop_guard:ping_pong:1.4.0", signal.Fingerprint);
        Assert.Equal("2", signal.Facts["agents_involved"]);
        var all = signal.Summary + string.Join('|', signal.Facts.Keys) + string.Join('|', signal.Facts.Values) + signal.Fingerprint;
        Assert.DoesNotContain("charles", all);
        Assert.DoesNotContain("tessa", all);
        Assert.DoesNotContain("secret plan", all);
        Assert.DoesNotContain("gc-42", all);
    }

    [Fact]
    public void An_ok_verdict_makes_no_signal()
    {
        Assert.Null(LoopGuardIssue.ToSignal(GuardVerdict.Ok, "1", "1", _scope, _t));
    }

    [Fact]
    public void The_rendered_issue_has_the_marker_first_the_declared_facts_and_passes_the_gate()
    {
        var signal = LoopGuardIssue.ToSignal(Trip(), "1.4.0", "pp-7", _scope, _t)!;
        var template = new LoopGuardIssueTemplate();
        var gate = new IssueRedactionGate(new Redactor());

        var gated = gate.Apply(signal, template.DeclaredFactKeys);
        var issue = template.Render(gated.Signal!, new GroupSummary(3, _t.AddHours(-2), _t, "1.4.0", "1.4.0"), "Bazaar");

        Assert.True(gated.Passed);
        Assert.Equal(0, gated.FactsDropped);
        Assert.StartsWith("<!-- bazaar-issue-fp: loop_guard:ping_pong:1.4.0 -->", issue.Body, StringComparison.Ordinal);
        Assert.Equal("Loop guard tripped: ping_pong", issue.Title);
        Assert.Contains("Trips seen: 3", issue.Body, StringComparison.Ordinal);
        Assert.Contains("`pp-7`", issue.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("charles", issue.Body, StringComparison.Ordinal);
        Assert.True(gate.CheckRendered(issue).Passed);
    }

    [Fact]
    public void Template_text_neutralises_comment_terminators_control_characters_and_long_titles()
    {
        Assert.DoesNotContain("-->", IssueTemplateText.Inline("a --> b <!-- c"), StringComparison.Ordinal);
        Assert.DoesNotContain('\n', IssueTemplateText.Inline("a\nb"));
        Assert.Equal(IssueTemplateText.MaxTitleLength, IssueTemplateText.Title(new string('x', 500)).Length);
    }

    [Fact]
    public async Task The_reporter_is_off_by_default_and_submits_only_trips_when_on()
    {
        var intake = new Intake();
        var off = new LoopGuardIssueReporter(intake, Options.Create(new IssueFilerOptions()));
        var on = new LoopGuardIssueReporter(intake, Options.Create(new IssueFilerOptions { LoopGuardSourceEnabled = true }));
        var ct = TestContext.Current.CancellationToken;

        Assert.Null(await off.ReportAsync(Trip(), "1", "1", ct));
        Assert.Empty(intake.Seen);
        Assert.Null(await on.ReportAsync(GuardVerdict.Ok, "1", "1", ct));
        Assert.NotNull(await on.ReportAsync(Trip(), "1", "1", ct));
        Assert.Equal("service:issue-filer-source-loop-guard", intake.Submitter!.ToString());
        Assert.Single(intake.Seen);
    }

    [Fact]
    public async Task The_trip_observer_reports_only_the_kind_and_the_agent_count()
    {
        var intake = new Intake();
        var reporter = new LoopGuardIssueReporter(intake, Options.Create(new IssueFilerOptions { LoopGuardSourceEnabled = true }));
        var observer = new LoopGuardTripObserver(reporter, new Versions());
        var trip = new Bazaar.LoopGuard.Abstractions.LoopTrip(Guid.NewGuid(), "ping_pong", "charles keeps quoting the secret plan", [Guid.NewGuid(), Guid.NewGuid()]);

        await observer.ObserveAsync(trip, TestContext.Current.CancellationToken);

        var signal = Assert.Single(intake.Seen);
        Assert.Equal("2", signal.Facts["agents_involved"]);
        Assert.Equal("loop_guard:ping_pong:9.9.9", signal.Fingerprint);
        var all = signal.Summary + string.Join('|', signal.Facts.Values) + signal.Fingerprint;
        Assert.DoesNotContain("charles", all);
        Assert.DoesNotContain("secret", all);
        Assert.DoesNotContain(trip.GcId.ToString(), all);
    }

    private sealed class Versions : ILoopGuardVersions
    {
        public string RuntimeVersion => "9.9.9";

        public string PromptPackVersion => "pp-1";
    }

    private sealed class Intake : IIssueSignalIntake
    {
        public List<IssueSignal> Seen { get; } = [];
        public Principal? Submitter { get; private set; }

        public ValueTask<IntakeResult> SubmitAsync(IssueSignal signal, Principal submittedBy, CancellationToken ct)
        {
            Seen.Add(signal);
            Submitter = submittedBy;
            return ValueTask.FromResult(new IntakeResult(IntakeOutcome.Accepted));
        }
    }
}
