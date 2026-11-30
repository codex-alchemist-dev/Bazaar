using Bazaar.Server.HardwareProbe;
using Cdax.Core;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.ResourceLedger.Tests;

/// <summary>The live diagnostic (doc 74 section 7).</summary>
public sealed class LiveDiagnosticTests
{
    private static readonly DateTimeOffset _at = new(2026, 11, 30, 0, 0, 0, TimeSpan.Zero);

    private static void Feed(LiveDiagnostic d, int count, double wall, double cpu, double rss = 0, string op = "op")
    {
        for (var i = 0; i < count; i++)
        {
            d.Record(new DiagnosticSample("svc", op, wall, cpu, rss, false, _at, null));
        }
    }

    [Theory]
    [InlineData(100, 90, 0, WorkloadClass.CpuBound)]
    [InlineData(100, 10, 0, WorkloadClass.IoBound)]
    [InlineData(1000, 10, 0, WorkloadClass.NetworkBound)]
    [InlineData(100, 10, 300, WorkloadClass.MemoryBound)]
    [InlineData(0.2, 0.1, 0, WorkloadClass.Negligible)]
    [InlineData(100, 70, 0, WorkloadClass.Indeterminate)]
    public void The_median_decides_the_class(double wall, double cpu, double rss, WorkloadClass expected)
    {
        var d = new LiveDiagnostic();
        Feed(d, 10, wall, cpu, rss);

        Assert.Equal(expected, d.Finding("svc", "op").Observed);
    }

    [Fact]
    public void Too_few_samples_is_indeterminate_never_a_guess()
    {
        var d = new LiveDiagnostic();
        Feed(d, 4, 100, 99);

        var f = d.Finding("svc", "op");

        Assert.Equal(WorkloadClass.Indeterminate, f.Observed);
        Assert.Equal(4, f.SampleCount);
        Assert.False(f.Degraded);
    }

    [Fact]
    public void One_cold_start_does_not_reclassify_an_operation()
    {
        var d = new LiveDiagnostic();
        d.Register("svc", "op", WorkloadClass.CpuBound);
        Feed(d, 9, 100, 90);
        d.Record(new DiagnosticSample("svc", "op", 5000, 10, 0, false, _at, null));

        var f = d.Finding("svc", "op");

        Assert.Equal(WorkloadClass.CpuBound, f.Observed);
        Assert.False(f.Degraded);
    }

    [Fact]
    public void A_class_that_differs_from_the_declared_baseline_is_degraded_and_a_match_is_a_clean_finding()
    {
        var d = new LiveDiagnostic();
        d.Register("svc", "slow", WorkloadClass.CpuBound);
        d.Register("svc", "fine", WorkloadClass.CpuBound);
        Feed(d, 10, 100, 10, op: "slow");
        Feed(d, 10, 100, 90, op: "fine");

        Assert.True(d.Finding("svc", "slow").Degraded);
        Assert.False(d.Finding("svc", "fine").Degraded);
        Assert.Equal(2, d.Findings().Count);
    }

    [Fact]
    public void The_window_keeps_only_the_newest_samples()
    {
        var tuning = new DiagnosticTuningSource();
        tuning.Set(new DiagnosticTuning { WindowSize = 5 });
        var d = new LiveDiagnostic(tuning);
        Feed(d, 20, 100, 90);

        Assert.Equal(5, d.Finding("svc", "op").SampleCount);
    }

    [Fact]
    public void An_unknown_operation_is_a_finding_with_zero_samples()
    {
        var f = new LiveDiagnostic().Finding("svc", "nothing");

        Assert.Equal(0, f.SampleCount);
        Assert.Equal(WorkloadClass.Indeterminate, f.Observed);
    }

    [Fact]
    public void Record_never_throws_on_bad_input_and_is_safe_under_concurrency()
    {
        var d = new LiveDiagnostic();

        d.Record(null!);
        d.Record(new DiagnosticSample("", "op", 1, 1, 1, false, _at, null));
        d.Record(new DiagnosticSample("svc", "op", double.NaN, 1, 1, false, _at, null));
        _ = Parallel.For(0, 2000, i =>
        {
            d.Record(new DiagnosticSample("svc", "op" + (i % 7), 50, 40, 0, true, _at, null));
            _ = d.Findings();
        });

        Assert.Equal(7, d.Findings().Count);
    }
}

/// <summary>The capability drift registry (doc 74 section 8).</summary>
public sealed class CapabilityTests
{
    private sealed class FixedCheck(string id, Func<CapabilityFinding?> result) : ICapabilityCheck
    {
        public string CheckId => id;

        public Task<CapabilityFinding?> RunAsync(CapabilityContext context, CancellationToken ct) => Task.FromResult(result());
    }

    private sealed class ThrowingCheck : ICapabilityCheck
    {
        public string CheckId => "boom";

        public Task<CapabilityFinding?> RunAsync(CapabilityContext context, CancellationToken ct) => throw new InvalidOperationException("secret path /home/x");
    }

    private static CapabilityFinding Finding(string id, CheckOutcome outcome, string actual = "cpu") => new(id, "s", "npu", actual, outcome, "d");

    [Fact]
    public async Task A_check_that_throws_is_not_run_and_never_counted_clean_and_leaks_no_text()
    {
        var service = new CapabilityService([new ThrowingCheck()]);

        var results = await service.RunAsync(TestContext.Current.CancellationToken);

        var f = Assert.Single(results);
        Assert.Equal(CheckOutcome.NotRun, f.Outcome);
        Assert.DoesNotContain("secret", f.Detail, StringComparison.Ordinal);
        Assert.Single(service.Unclean());
    }

    [Fact]
    public async Task A_drift_is_audited_once_by_the_system_actor_and_again_only_when_it_changes()
    {
        var audit = new RecordingAuditLog();
        var actual = "cpu";
        var service = new CapabilityService([new FixedCheck("x", () => Finding("x", CheckOutcome.Drifted, actual))], audit);

        await service.RunAsync(TestContext.Current.CancellationToken);
        await service.RunAsync(TestContext.Current.CancellationToken);
        actual = "gpu";
        await service.RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(2, audit.Entries.Count(e => e.Kind == LedgerAuditKinds.CapabilityDriftDetected));
        Assert.All(audit.Entries, e => Assert.Equal("system:resource-ledger", e.Actor));
    }

    [Fact]
    public async Task A_clean_finding_is_kept_and_a_not_applicable_check_leaves_no_finding()
    {
        var service = new CapabilityService([new FixedCheck("a", () => Finding("a", CheckOutcome.Clean)), new FixedCheck("b", () => null)]);

        await service.RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal("a", Assert.Single(service.Findings()).CheckId);
        Assert.Empty(service.Unclean());
    }

    [Fact]
    public async Task Drift_is_detected_in_both_directions_through_the_reported_path()
    {
        var registry = new ActualPathRegistry();
        var check = new ReportedPathCheck("local.execution_provider", "local", "npu", registry);
        var ct = TestContext.Current.CancellationToken;

        var unreported = await check.RunAsync(new CapabilityContext(DateTimeOffset.UnixEpoch), ct);
        registry.Report("local.execution_provider", "local", "cpu");
        var drifted = await check.RunAsync(new CapabilityContext(DateTimeOffset.UnixEpoch), ct);
        registry.Report("local.execution_provider", "local", "npu");
        var clean = await check.RunAsync(new CapabilityContext(DateTimeOffset.UnixEpoch), ct);

        Assert.Equal(CheckOutcome.NotRun, unreported!.Outcome);
        Assert.Equal(CheckOutcome.Drifted, drifted!.Outcome);
        Assert.Equal(CheckOutcome.Clean, clean!.Outcome);
    }

    [Theory]
    [InlineData(10, CheckOutcome.Drifted)]
    [InlineData(11, CheckOutcome.Clean)]
    [InlineData(12, CheckOutcome.Clean)]
    public async Task The_runtime_must_be_in_the_supported_set(int major, CheckOutcome expected)
    {
        var f = await new DotnetVersionCheck(() => major).RunAsync(new CapabilityContext(DateTimeOffset.UnixEpoch), TestContext.Current.CancellationToken);

        Assert.Equal(expected, f!.Outcome);
    }

    [Fact]
    public async Task Virtualization_with_no_profile_is_not_run_and_a_present_but_unusable_cpu_feature_is_drift()
    {
        var ct = TestContext.Current.CancellationToken;
        var none = await new VirtualizationCheck(new FixedReader(null)).RunAsync(new CapabilityContext(DateTimeOffset.UnixEpoch), ct);
        var unusable = await new VirtualizationCheck(new FixedReader(Profile(("virt:0", "hardware_virtualization", "true"), ("virt:0", "usable", "false")))).RunAsync(new CapabilityContext(DateTimeOffset.UnixEpoch), ct);
        var absent = await new VirtualizationCheck(new FixedReader(Profile(("cpu:0", "logical_threads", "8")))).RunAsync(new CapabilityContext(DateTimeOffset.UnixEpoch), ct);

        Assert.Equal(CheckOutcome.NotRun, none!.Outcome);
        Assert.Equal(CheckOutcome.Drifted, unusable!.Outcome);
        Assert.Null(absent);
    }

    internal static HardwareProfile Profile(params (string Key, string Attr, string Value)[] facts) =>
        new("server", 1, DateTimeOffset.UnixEpoch, DeviceClass.Server, "test",
            [.. facts.Select(f => new MergedFact(KindOf(f.Key), f.Key, f.Attr, f.Value, "test", ClaimConfidence.Reported))],
            []);

    private static FacetKind KindOf(string key) => key.Split(':')[0] switch
    {
        "cpu" => FacetKind.Cpu,
        "memory" => FacetKind.Memory,
        "gpu" => FacetKind.Gpu,
        "npu" => FacetKind.Npu,
        "virt" => FacetKind.Virtualization,
        _ => FacetKind.Disk,
    };

    internal sealed class FixedReader(HardwareProfile? profile) : IHardwareProfileReader
    {
        public Task<HardwareProfile?> CurrentAsync(string deviceId, CancellationToken ct) => Task.FromResult(profile);
    }
}
