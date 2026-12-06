using System.Reflection;
using Bazaar.Server.Security.Audit;
using Cdax.Core;
using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.Backup.RestoreVerification.Tests;

/// <summary>The sampled integrity check (doc 76 section 10.1): random, read only, and a finding only notifies.</summary>
public sealed class IntegritySamplerTests
{
    private static readonly DateTimeOffset _now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    private static FakeObjectStore Store(int count)
    {
        var store = new FakeObjectStore();
        for (var i = 0; i < count; i++)
        {
            store.Add("a" + i.ToString("D2", System.Globalization.CultureInfo.InvariantCulture));
        }

        return store;
    }

    [Fact]
    public async Task Zero_percent_samples_nothing_and_one_hundred_samples_everything()
    {
        var none = await new IntegritySampler(Store(10), new FixedClock(_now)).SampleAsync(0, 2, CancellationToken.None);
        var all = await new IntegritySampler(Store(10), new FixedClock(_now)).SampleAsync(100, 2, CancellationToken.None);

        Assert.Equal((10, 0, IntegrityAction.None), (none.Listed, none.Sampled, none.Action));
        Assert.Equal((10, 10, IntegrityAction.None), (all.Listed, all.Sampled, all.Action));
    }

    [Fact]
    public async Task The_sample_follows_the_random_source_so_a_chosen_object_is_the_one_hashed()
    {
        var store = Store(4);
        store.Hashes["a01"] = "flipped";
        store.Hashes.Remove("a03");
        var calls = 0;
        // Pick the second and fourth listed objects only.
        var sampler = new IntegritySampler(store, new FixedClock(_now), _ => calls++ % 2 == 1 ? 0 : 99);

        var report = await sampler.SampleAsync(50, 2, CancellationToken.None);

        Assert.Equal(2, report.Sampled);
        Assert.Equal(["a03"], report.MissingObjects);
        var mismatch = Assert.Single(report.HashMismatches);
        Assert.Equal(("a01", "flipped"), (mismatch.Address, mismatch.ActualHash));
        Assert.Equal(IntegrityAction.Notify, report.Action);
        Assert.Equal(2, store.HashCalls);
    }

    [Fact]
    public async Task The_default_random_source_samples_about_the_asked_share()
    {
        var report = await new IntegritySampler(Store(400), new FixedClock(_now)).SampleAsync(50, 8, CancellationToken.None);

        Assert.InRange(report.Sampled, 120, 280);
    }

    [Fact]
    public async Task A_percent_outside_zero_to_one_hundred_or_a_zero_concurrency_is_refused()
    {
        var sampler = new IntegritySampler(Store(1), new FixedClock(_now));

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () => await sampler.SampleAsync(101, 1, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () => await sampler.SampleAsync(-1, 1, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () => await sampler.SampleAsync(5, 0, CancellationToken.None));
    }

    [Fact]
    public void Nothing_in_the_module_can_start_a_restore_because_it_does_not_reference_the_backup_component()
    {
        var referenced = typeof(IntegritySampler).Assembly.GetReferencedAssemblies().Select(a => a.Name).ToArray();

        Assert.DoesNotContain("Bazaar.Server.Components.Backup", referenced);
        Assert.DoesNotContain("Cdax.Backup", referenced);
        Assert.Equal(["None", "Notify"], Enum.GetNames<IntegrityAction>());
    }
}

/// <summary>The drill planner (doc 76 section 10.2): measured inputs only, the stage formula, and no estimate from unusable inputs.</summary>
public sealed class RestoreDrillPlannerTests
{
    private static readonly DateTimeOffset _now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    private static DrillMeasurements Measured(Func<DrillMeasurements, DrillMeasurements>? change = null)
    {
        var m = new DrillMeasurements(
            _now.AddDays(-10),
            BaseSetBytes: 2_000, WalBytes: 1_000, VaultBundleBytes: 500, BlobBytes: 6_000, SoulFolderBytes: 500,
            DownlinkBytesPerSecondP50: 20, DownlinkBytesPerSecondP10: 10,
            PostgresRestoreBytesPerSecond: 40, WalReplayBytesPerSecond: 20,
            BlobCount: 300, VerifyChecksPerSecond: 10, Concurrency: 8,
            CpuHeadroom: 0.5, DiskHeadroom: 0.5, MemoryHeadroom: 0.5, ReachableTargets: 2, TargetsWithNewestSnapshot: 2);
        return change is null ? m : change(m);
    }

    private static readonly DrillPlannerOptions _options = new(TimeSpan.FromHours(24), 25, 1.5);

    [Fact]
    public void The_estimate_is_fetch_plus_base_restore_plus_replay_plus_verify_times_the_safety_factor()
    {
        var estimate = RestoreDrillPlanner.Plan(Measured(), _options, 10_000, _now);

        Assert.True(estimate.Computed);
        Assert.Equal(TimeSpan.FromSeconds(1_000), estimate.FetchTime); // 10 000 bytes at 10 B/s
        Assert.Equal(TimeSpan.FromSeconds(50), estimate.BaseRestoreTime); // 2 000 at 40 B/s
        Assert.Equal(TimeSpan.FromSeconds(50), estimate.WalReplayTime); // 1 000 at 20 B/s
        Assert.Equal(TimeSpan.FromSeconds(30), estimate.VerifyTime); // 300 checks at 10/s
        Assert.Equal(TimeSpan.FromSeconds(1_695), estimate.Conservative); // (1000 + 50 + 50 + 30) * 1.5
        Assert.Equal(TimeSpan.FromSeconds(1_695 - 750), estimate.Typical); // fetch at 20 B/s is 500 s
        Assert.Equal("fetch", estimate.Bottleneck);
        Assert.Equal(TimeSpan.FromDays(10), estimate.InputAge);
        Assert.False(estimate.Stale);
        Assert.False(estimate.ExceedsRto);
        Assert.Empty(estimate.Issues);
    }

    [Fact]
    public void The_bandwidth_need_is_the_largest_transfer_set_over_the_rto_budget()
    {
        var estimate = RestoreDrillPlanner.Plan(Measured(), new DrillPlannerOptions(TimeSpan.FromSeconds(100), 25, 1), 10_000, _now);

        Assert.Equal(60.0, estimate.RequiredBytesPerSecond); // 6 000 bytes of blobs in 100 s
    }

    [Fact]
    public void An_estimate_longer_than_the_rto_target_is_flagged()
    {
        var estimate = RestoreDrillPlanner.Plan(Measured(), new DrillPlannerOptions(TimeSpan.FromSeconds(600), 25, 1.5), 10_000, _now);

        Assert.True(estimate.ExceedsRto);
        Assert.Contains(DrillEstimateIssues.ExceedsRto, estimate.Issues);
    }

    [Theory]
    [InlineData(10_000, false)]
    [InlineData(12_500, false)]
    [InlineData(12_600, true)]
    [InlineData(7_400, true)]
    [InlineData(7_500, false)]
    public void The_estimate_is_stale_when_the_set_size_moved_more_than_the_configured_percentage(long current, bool stale)
    {
        var estimate = RestoreDrillPlanner.Plan(Measured(), _options, current, _now);

        Assert.Equal(stale, estimate.Stale);
        Assert.Equal(stale, estimate.Issues.Contains(DrillEstimateIssues.SetSizeChanged));
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void An_unusable_throughput_gives_no_estimate_instead_of_zero_or_infinity(double bad)
    {
        var estimate = RestoreDrillPlanner.Plan(Measured(m => m with { DownlinkBytesPerSecondP10 = bad }), _options, 10_000, _now);

        Assert.False(estimate.Computed);
        Assert.Equal([DrillEstimateIssues.InvalidThroughput], estimate.Issues);
        Assert.Equal(TimeSpan.Zero, estimate.Conservative);
    }

    [Fact]
    public void A_negative_size_or_a_safety_factor_below_one_gives_no_estimate()
    {
        Assert.Contains(DrillEstimateIssues.InvalidSize, RestoreDrillPlanner.Plan(Measured(m => m with { WalBytes = -1 }), _options, 10_000, _now).Issues);
        Assert.Contains(DrillEstimateIssues.InvalidSize, RestoreDrillPlanner.Plan(Measured(), _options, -5, _now).Issues);
        Assert.False(RestoreDrillPlanner.Plan(Measured(), new DrillPlannerOptions(TimeSpan.FromHours(1), 25, 0.5), 10_000, _now).Computed);
        Assert.False(RestoreDrillPlanner.Plan(Measured(), new DrillPlannerOptions(TimeSpan.Zero, 25, 1.5), 10_000, _now).Computed);
    }

    [Fact]
    public void The_bottleneck_is_the_longest_stage()
    {
        var estimate = RestoreDrillPlanner.Plan(Measured(m => m with { PostgresRestoreBytesPerSecond = 0.1, DownlinkBytesPerSecondP10 = 1_000_000 }), _options, 10_000, _now);

        Assert.Equal("base_restore", estimate.Bottleneck);
    }

    [Fact]
    public void An_empty_set_that_stays_empty_is_not_stale()
    {
        var zero = Measured(m => m with { BaseSetBytes = 0, WalBytes = 0, VaultBundleBytes = 0, BlobBytes = 0, SoulFolderBytes = 0, BlobCount = 0 });

        Assert.False(RestoreDrillPlanner.Plan(zero, _options, 0, _now).Stale);
        Assert.True(RestoreDrillPlanner.Plan(zero, _options, 10, _now).Stale);
    }
}

/// <summary>The service, its audit trail and its options (doc 76 section 10.2).</summary>
public sealed class RestoreVerificationServiceTests
{
    private static readonly DateTimeOffset _now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
    private static readonly RestoreStep[] _ordered = [RestoreStep.Objects, RestoreStep.Database, RestoreStep.Verify];
    private static readonly Principal _owner = Principal.User("owner");

    private static (RestoreVerificationService Service, RecordingAuditLog Audit, FakeObjectStore Objects) Rig(bool clean = true, bool failAudit = false)
    {
        var objects = new FakeObjectStore();
        objects.Add("aa");
        if (!clean)
        {
            objects.Add("bb", stored: "ff");
        }

        var refs = new FakeReferences(new ObjectReference("blob-1", "aa"), new ObjectReference("blob-2", clean ? "aa" : "bb"));
        var clock = new FixedClock(_now);
        var audit = new RecordingAuditLog { Fail = failAudit };
        var service = new RestoreVerificationService(
            new RestoreVerifier(objects, refs, clock), new IntegritySampler(objects, clock, _ => 0), audit, RestoreVerificationOptions.Default, clock);
        return (service, audit, objects);
    }

    private static DrillMeasurements Measurements() => new(
        _now, 100, 100, 100, 100, 100, 20, 10, 40, 20, 10, 10, 8, 0.5, 0.5, 0.5, 1, 1);

    [Fact]
    public async Task A_clean_verification_writes_no_finding_entry()
    {
        var (service, audit, _) = Rig();

        var report = await service.VerifyAsync(_ordered, _owner, CancellationToken.None);

        Assert.True(report.Clean);
        Assert.Empty(audit.Entries);
    }

    [Fact]
    public async Task A_finding_is_audited_with_the_acting_principal_and_counts_but_no_object_names()
    {
        var (service, audit, _) = Rig(clean: false);

        var report = await service.VerifyAsync(_ordered, _owner, CancellationToken.None);

        Assert.False(report.Clean);
        var entry = Assert.Single(audit.Entries);
        Assert.Equal(RestoreVerificationAuditKinds.Finding, entry.Kind);
        Assert.Equal("user:owner", entry.Actor);
        Assert.Contains("\"hash_mismatches\":1", entry.Payload, StringComparison.Ordinal);
        Assert.DoesNotContain("bb", entry.Payload, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_sample_is_audited_as_the_scheduled_service_principal_and_a_finding_adds_an_entry()
    {
        var (service, audit, objects) = Rig();
        objects.Hashes["aa"] = "ff";

        var report = await service.SampleAsync(RestoreVerificationService.Scheduled, CancellationToken.None);

        Assert.Equal(IntegrityAction.Notify, report.Action);
        Assert.Equal(["backup.verify.sampled", "backup.verify.finding"], audit.Entries.Select(e => e.Kind).ToArray());
        Assert.All(audit.Entries, e => Assert.Equal("service:kodo", e.Actor));
    }

    [Fact]
    public async Task A_clean_drill_is_complete_and_audited_with_the_report_hash()
    {
        var (service, audit, _) = Rig();

        var drill = await service.CompleteDrillAsync(_ordered, Measurements(), 500, RestoreVerificationService.Scheduled, CancellationToken.None);

        Assert.Equal(DrillOutcome.Complete, drill.Outcome);
        Assert.False(drill.ReleaseGateRed);
        Assert.True(drill.Estimate.Computed);
        Assert.Equal(RestoreVerificationService.Scheduled, drill.RecordedBy);
        var entry = Assert.Single(audit.Entries);
        Assert.Equal(RestoreVerificationAuditKinds.DrillCompleted, entry.Kind);
        Assert.Contains(RestoreVerificationService.ReportHash(drill.Report), entry.Payload, StringComparison.Ordinal);
        Assert.Contains(drill.DrillId.ToString("D"), entry.Payload, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_drill_with_findings_completes_with_issues_and_is_red_for_the_release_gate()
    {
        var (service, audit, _) = Rig(clean: false);

        var drill = await service.CompleteDrillAsync(_ordered, Measurements(), 500, _owner, CancellationToken.None);

        Assert.Equal(DrillOutcome.CompleteWithIssues, drill.Outcome);
        Assert.True(drill.ReleaseGateRed);
        Assert.Equal([RestoreVerificationAuditKinds.Finding, RestoreVerificationAuditKinds.DrillCompleted], audit.Entries.Select(e => e.Kind).ToArray());
    }

    [Fact]
    public async Task A_drill_that_verified_out_of_order_is_never_complete()
    {
        var (service, _, objects) = Rig();

        var drill = await service.CompleteDrillAsync([RestoreStep.Database, RestoreStep.Verify], Measurements(), 500, _owner, CancellationToken.None);

        Assert.True(drill.ReleaseGateRed);
        Assert.Equal(RestoreOrder.ObjectsNotRestoredFirst, drill.Report.NotCleanReason);
        Assert.Equal(0, objects.ListCalls);
    }

    [Fact]
    public async Task When_the_audit_log_is_down_the_run_fails_instead_of_going_unrecorded()
    {
        var (service, _, _) = Rig(clean: false, failAudit: true);

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await service.VerifyAsync(_ordered, _owner, CancellationToken.None));
    }

    [Fact]
    public void The_report_hash_ignores_the_run_time_and_changes_with_any_finding()
    {
        var a = new RestoreVerificationReport(_ordered, [], [], [], [], 1, 1, _now);
        var later = a with { At = _now.AddHours(1) };
        var dirty = a with { UnreferencedObjects = ["x"] };

        Assert.Equal(RestoreVerificationService.ReportHash(a), RestoreVerificationService.ReportHash(later));
        Assert.NotEqual(RestoreVerificationService.ReportHash(a), RestoreVerificationService.ReportHash(dirty));
        Assert.Equal(64, RestoreVerificationService.ReportHash(a).Length);
    }

    [Fact]
    public void The_options_keep_the_documented_defaults_and_never_loosen_a_bound()
    {
        var defaults = RestoreVerificationComponent.Options(new ConfigurationBuilder().Build());
        Assert.Equal((5, 8, TimeSpan.FromHours(24), 25), (defaults.SamplePercent, defaults.Concurrency, defaults.Planner.RtoTarget, defaults.Planner.StalePercent));

        var set = RestoreVerificationComponent.Options(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["SamplePercent"] = "10",
            ["Concurrency"] = "16",
            ["RtoTargetHours"] = "12",
            ["StalePercent"] = "40",
            ["SafetyFactor"] = "2",
        }).Build());
        Assert.Equal((10, 16, TimeSpan.FromHours(12), 40, 2.0), (set.SamplePercent, set.Concurrency, set.Planner.RtoTarget, set.Planner.StalePercent, set.Planner.SafetyFactor));

        var bad = RestoreVerificationComponent.Options(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["SamplePercent"] = "101",
            ["Concurrency"] = "0",
            ["RtoTargetHours"] = "-3",
            ["StalePercent"] = "x",
            ["SafetyFactor"] = "0.5",
        }).Build());
        Assert.Equal((5, 8, TimeSpan.FromHours(24), 25, 1.5), (bad.SamplePercent, bad.Concurrency, bad.Planner.RtoTarget, bad.Planner.StalePercent, bad.Planner.SafetyFactor));
    }

    [Fact]
    public void The_module_manifest_is_a_provider_that_depends_only_on_audit_and_is_off_by_default()
    {
        var manifest = RestoreVerificationComponent.ManifestDefinition;

        Assert.Equal("backup-restore-verification", manifest.Id);
        Assert.Equal(ComponentKind.Provider, manifest.Kind);
        Assert.False(manifest.EnabledByDefault);
        Assert.Equal(["audit"], manifest.DependsOn);
        Assert.Equal(["backup-verification:restore"], manifest.Provides);
        Assert.True(RestoreVerificationSelfTest.Passes());
    }

    [Fact]
    public void The_abstractions_project_has_no_third_party_dependency()
    {
        var referenced = typeof(RestoreVerificationReport).Assembly.GetReferencedAssemblies().Select(a => a.Name).ToArray();

        Assert.All(referenced, name => Assert.True(
            name is "Cdax.Core" || name!.StartsWith("System", StringComparison.Ordinal) || name is "mscorlib" or "netstandard", name));
        _ = Assembly.GetExecutingAssembly();
    }
}
