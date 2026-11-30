using Cdax.Telemetry.Redaction;

namespace Bazaar.Server.IssueFiler.Tests;

public class RedactionGateTests
{
    private const string _canary = "ghp_abcdefghijklmnopqrstuvwxyz0123456789";
    private static readonly HashSet<string> _declared = new(["module", "state"], StringComparer.Ordinal);

    private static IssueSignal Signal(IReadOnlyDictionary<string, string>? facts = null, string summary = "probe failed", string? version = "0.1.0") =>
        new("kodo.incident", "issue-filer-source-kodo", "fp-1", new SignalScope("install", "main"), Severity.Error, summary,
            facts ?? new Dictionary<string, string> { ["module"] = "vault", ["state"] = "down" }, version, DateTimeOffset.UnixEpoch);

    [Fact]
    public void A_clean_signal_passes_unchanged()
    {
        var result = new IssueRedactionGate(new Redactor()).Apply(Signal(), _declared);

        Assert.True(result.Passed);
        Assert.Equal(0, result.FieldsChanged);
        Assert.Equal("vault", result.Signal!.Facts["module"]);
    }

    [Fact]
    public void A_canary_in_a_declared_fact_or_the_summary_never_reaches_the_redacted_signal()
    {
        var gate = new IssueRedactionGate(new Redactor());
        var fact = gate.Apply(Signal(new Dictionary<string, string> { ["module"] = "token=" + _canary }), _declared);
        var summary = gate.Apply(Signal(summary: "Authorization: Bearer " + _canary), _declared);

        foreach (var result in new[] { fact, summary })
        {
            Assert.True(result.Passed);
            Assert.True(result.FieldsChanged >= 1);
            var text = result.Signal!.Summary + string.Concat(result.Signal.Facts.Values);
            Assert.DoesNotContain(_canary, text);
        }
    }

    [Fact]
    public void Facts_the_template_did_not_declare_are_dropped_and_counted_even_when_clean()
    {
        var result = new IssueRedactionGate(new Redactor()).Apply(
            Signal(new Dictionary<string, string> { ["module"] = "vault", ["host"] = "box1", ["extra"] = _canary }), _declared);

        Assert.True(result.Passed);
        Assert.Equal(2, result.FactsDropped);
        Assert.Equal(["module"], result.Signal!.Facts.Keys);
    }

    [Fact]
    public void A_failed_or_residual_redaction_holds_the_item_with_a_machine_reason_and_no_signal()
    {
        foreach (var status in new[] { RedactionStatus.Failed, RedactionStatus.Residual })
        {
            var gate = new IssueRedactionGate(new FixedRedactor(status), _ => false);

            var result = gate.Apply(Signal(), _declared);

            Assert.False(result.Passed);
            Assert.Null(result.Signal);
            Assert.Equal(HoldReasons.ResidualScan, result.HoldReason);
        }
    }

    [Fact]
    public void A_redactor_that_throws_holds_the_item()
    {
        var result = new IssueRedactionGate(new ThrowingRedactor(), _ => false).Apply(Signal(), _declared);

        Assert.False(result.Passed);
        Assert.Equal(HoldReasons.ResidualScan, result.HoldReason);
    }

    [Fact]
    public void A_rendered_issue_with_a_residual_secret_is_held_and_a_clean_one_passes()
    {
        var gate = new IssueRedactionGate(new Redactor());
        var clean = new RenderedIssue("Incident: vault down", "<!-- m -->\nbody", "<!-- m -->", ["bazaar-auto"]);
        var dirty = clean with { Body = "leaked " + _canary };

        Assert.True(gate.CheckRendered(clean).Passed);
        var held = gate.CheckRendered(dirty);
        Assert.False(held.Passed);
        Assert.Equal(HoldReasons.ResidualScan, held.HoldReason);
    }

    [Fact]
    public void A_residual_scan_that_throws_holds_the_rendered_issue()
    {
        var gate = new IssueRedactionGate(new FixedRedactor(RedactionStatus.Ok), _ => throw new InvalidOperationException("scan"));

        Assert.False(gate.CheckRendered(new RenderedIssue("t", "b", "m", [])).Passed);
    }

    [Fact]
    public void The_held_result_carries_counts_only()
    {
        var result = new IssueRedactionGate(new Redactor()).CheckRendered(new RenderedIssue("t", "x " + _canary, "m", []));

        Assert.DoesNotContain(_canary, result.ToString());
    }

    private sealed class FixedRedactor(RedactionStatus status) : IFieldRedactor
    {
        public RedactionResult Redact(RedactionClass fieldClass, string? input) => new(input ?? string.Empty, RedactionCounts.None, status);
    }

    private sealed class ThrowingRedactor : IFieldRedactor
    {
        public RedactionResult Redact(RedactionClass fieldClass, string? input) => throw new InvalidOperationException("redactor down");
    }
}
