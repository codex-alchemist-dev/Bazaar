using Cdax.Core;
using Microsoft.Extensions.Time.Testing;
using static Bazaar.Server.HardwareProbe.Tests.Claims;

namespace Bazaar.Server.HardwareProbe.Tests;

/// <summary>The probe service (doc 74 sections 5, 8, 11): orchestration, isolation of failures, versions, drift, audit and Principal attribution.</summary>
public sealed class HardwareProbeServiceTests
{
    private static readonly Principal _owner = Principal.User("dom");

    private readonly RecordingAuditLog _audit = new();
    private readonly RecordingPublisher _publisher = new();
    private readonly ProcessLocalHardwareProfileStore _store = new();
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 11, 30, 8, 0, 0, TimeSpan.Zero));

    private HardwareProbeService Service(IEnumerable<IHardwareFacetProvider> providers, HardwareProbeOptions? options = null, IEnumerable<IDriftEventPublisher>? publishers = null) =>
        new(providers, _store, new TableTierSource(TierTable.LoadShipped()), publishers ?? [_publisher], options ?? new HardwareProbeOptions(), _audit, clock: _clock);

    private static FakeProvider Cpu16(string id = "linux") =>
        new(id, Result(C(FacetKind.Cpu, HardwareFacts.CpuKey, HardwareFacts.LogicalThreads, "16", id + ".proc", ClaimConfidence.Authoritative)));

    [Fact]
    public async Task A_probe_merges_tiers_stores_and_attributes_the_audit_entry_to_the_principal()
    {
        using var service = Service([Cpu16()]);

        var run = await service.ProbeAsync(HardwareProbeService.SchedulerPrincipal, DeviceClass.Server, TestContext.Current.CancellationToken);

        Assert.Equal(1, run.Profile.Version);
        Assert.Equal(HardwareTier.Heavy, run.Tiers.Of(HardwareAxis.Compute));
        Assert.Equal("16", (await service.CurrentAsync("server", TestContext.Current.CancellationToken))!.Get(HardwareFacts.CpuKey, HardwareFacts.LogicalThreads));
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal("hardware.profile.recorded", entry.Kind);
        Assert.Equal("system:hardware-probe", entry.Actor);
        Assert.Equal(_clock.GetUtcNow(), entry.Ts);
    }

    [Fact]
    public async Task A_not_applicable_provider_contributes_nothing_and_is_not_an_error()
    {
        var wrongOs = new FakeProvider("windows", Result(C(FacetKind.Cpu, HardwareFacts.CpuKey, HardwareFacts.LogicalThreads, "999", "w", ClaimConfidence.Authoritative)), ProbeApplicability.NotApplicable);
        using var service = Service([wrongOs, Cpu16()]);

        var run = await service.ProbeAsync(_owner, DeviceClass.Server, TestContext.Current.CancellationToken);

        Assert.Equal("16", run.Profile.Get(HardwareFacts.CpuKey, HardwareFacts.LogicalThreads));
        Assert.Empty(run.Profile.Notes);
    }

    [Fact]
    public async Task A_throwing_provider_is_a_note_with_no_exception_text_and_the_others_still_count()
    {
        var bad = new FakeProvider("bad", FacetResult.Empty) { Throw = true };
        using var service = Service([bad, Cpu16()]);

        var run = await service.ProbeAsync(_owner, DeviceClass.Server, TestContext.Current.CancellationToken);

        var note = Assert.Single(run.Profile.Notes);
        Assert.Equal("provider.failed", note.Code);
        Assert.DoesNotContain("secret driver text", note.Detail, StringComparison.Ordinal);
        Assert.Equal("16", run.Profile.Get(HardwareFacts.CpuKey, HardwareFacts.LogicalThreads));
    }

    [Fact]
    public async Task A_provider_that_overruns_the_timeout_is_a_note()
    {
        var slow = new FakeProvider("slow", FacetResult.Empty) { Hang = true };
        using var service = Service([slow], new HardwareProbeOptions { ProviderTimeout = TimeSpan.FromMilliseconds(50) });

        var run = await service.ProbeAsync(_owner, DeviceClass.Server, TestContext.Current.CancellationToken);

        Assert.Equal("provider.timeout", Assert.Single(run.Profile.Notes).Code);
    }

    [Fact]
    public async Task Cancelling_the_caller_is_not_swallowed_as_a_timeout()
    {
        var slow = new FakeProvider("slow", FacetResult.Empty) { Hang = true };
        using var service = Service([slow]);
        using var cts = new CancellationTokenSource(50);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.ProbeAsync(_owner, DeviceClass.Server, cts.Token));
    }

    [Fact]
    public async Task Versions_increase_and_a_shrunk_attribute_publishes_an_error_event()
    {
        var first = new FakeProvider("p", Result(C(FacetKind.Memory, HardwareFacts.MemoryKey, HardwareFacts.TotalBytes, (32 * Gib).ToString(System.Globalization.CultureInfo.InvariantCulture), "p", ClaimConfidence.Authoritative)));
        var second = new FakeProvider("p", Result(C(FacetKind.Memory, HardwareFacts.MemoryKey, HardwareFacts.TotalBytes, (16 * Gib).ToString(System.Globalization.CultureInfo.InvariantCulture), "p", ClaimConfidence.Authoritative)));
        using var one = Service([first]);
        await one.ProbeAsync(_owner, DeviceClass.Server, TestContext.Current.CancellationToken);
        using var two = Service([second]);

        var run = await two.ProbeAsync(_owner, DeviceClass.Server, TestContext.Current.CancellationToken);

        Assert.Equal(2, run.Profile.Version);
        var e = Assert.Single(run.Drift);
        Assert.Equal(DriftSeverity.Error, e.Severity);
        Assert.Same(e, Assert.Single(_publisher.Events));
        Assert.Contains(_audit.Entries, a => a.Kind == "hardware.drift.detected" && a.Actor == "user:dom");
        Assert.Single(await _store.OpenDriftAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Events_below_the_notify_severity_are_stored_and_audited_but_not_published()
    {
        var before = new FakeProvider("p", Result(C(FacetKind.Cpu, HardwareFacts.CpuKey, HardwareFacts.Model, "A", "p", ClaimConfidence.Authoritative)));
        var after = new FakeProvider("p", Result(C(FacetKind.Cpu, HardwareFacts.CpuKey, HardwareFacts.Model, "B", "p", ClaimConfidence.Authoritative)));
        using var one = Service([before]);
        await one.ProbeAsync(_owner, DeviceClass.Server, TestContext.Current.CancellationToken);
        using var two = Service([after]);

        var run = await two.ProbeAsync(_owner, DeviceClass.Server, TestContext.Current.CancellationToken);

        Assert.Equal(DriftSeverity.Info, Assert.Single(run.Drift).Severity);
        Assert.Empty(_publisher.Events);
        Assert.Contains(_audit.Entries, a => a.Kind == "hardware.drift.detected");
    }

    [Fact]
    public async Task A_failing_sink_and_a_failing_audit_do_not_fail_the_probe()
    {
        var first = new FakeProvider("p", Result(C(FacetKind.Memory, HardwareFacts.MemoryKey, HardwareFacts.TotalBytes, "100", "p", ClaimConfidence.Authoritative)));
        var second = new FakeProvider("p", Result(C(FacetKind.Memory, HardwareFacts.MemoryKey, HardwareFacts.TotalBytes, "50", "p", ClaimConfidence.Authoritative)));
        using var one = Service([first]);
        await one.ProbeAsync(_owner, DeviceClass.Server, TestContext.Current.CancellationToken);
        _audit.Fail = true;
        using var two = Service([second], publishers: [new ThrowingPublisher(), _publisher]);

        var run = await two.ProbeAsync(_owner, DeviceClass.Server, TestContext.Current.CancellationToken);

        Assert.Equal(2, run.Profile.Version);
        Assert.Single(_publisher.Events);
    }

    [Fact]
    public async Task A_tier_override_is_audited_before_it_is_applied_and_changes_the_tiers()
    {
        using var service = Service([Cpu16()]);
        await service.ProbeAsync(_owner, DeviceClass.Server, TestContext.Current.CancellationToken);

        await service.SetTierOverrideAsync(_owner, "server", HardwareAxis.Compute, HardwareTier.Light, TestContext.Current.CancellationToken);

        var entry = Assert.Single(_audit.Entries, a => a.Kind == "hardware.tier.override_set");
        Assert.Equal("user:dom", entry.Actor);
        Assert.Contains("\"to\":\"light\"", entry.Payload, StringComparison.Ordinal);
        Assert.Contains("\"from\":\"none\"", entry.Payload, StringComparison.Ordinal);
        var tiers = await service.TiersAsync("server", TestContext.Current.CancellationToken);
        Assert.Equal(HardwareTier.Light, tiers!.Of(HardwareAxis.Compute));
        Assert.True(tiers.Axes.First(a => a.Axis == HardwareAxis.Compute).Overridden);
    }

    [Fact]
    public async Task An_override_that_cannot_be_audited_is_not_applied()
    {
        using var service = Service([Cpu16()]);
        await service.ProbeAsync(_owner, DeviceClass.Server, TestContext.Current.CancellationToken);
        _audit.Fail = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.SetTierOverrideAsync(_owner, "server", HardwareAxis.Compute, HardwareTier.Max, TestContext.Current.CancellationToken));

        Assert.Empty(await _store.OverridesAsync("server", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Clearing_an_override_returns_to_the_table()
    {
        using var service = Service([Cpu16()]);
        await service.ProbeAsync(_owner, DeviceClass.Server, TestContext.Current.CancellationToken);
        await service.SetTierOverrideAsync(_owner, "server", HardwareAxis.Compute, HardwareTier.Floor, TestContext.Current.CancellationToken);

        await service.SetTierOverrideAsync(_owner, "server", HardwareAxis.Compute, null, TestContext.Current.CancellationToken);

        Assert.Equal(HardwareTier.Heavy, (await service.TiersAsync("server", TestContext.Current.CancellationToken))!.Of(HardwareAxis.Compute));
    }

    [Fact]
    public async Task Redetect_audits_the_requesting_user_then_probes()
    {
        using var service = Service([Cpu16()]);

        var run = await service.RequestRedetectAsync(_owner, DeviceClass.Server, TestContext.Current.CancellationToken);

        Assert.Equal(1, run.Profile.Version);
        Assert.Equal(["hardware.redetect.requested", "hardware.profile.recorded"], _audit.Entries.Select(e => e.Kind));
        Assert.All(_audit.Entries, e => Assert.Equal("user:dom", e.Actor));
    }

    [Fact]
    public async Task Consent_audit_logs_the_path_count_and_never_a_path()
    {
        using var service = Service([]);

        await service.RecordReportImportConsentAsync(_owner, true, 2, TestContext.Current.CancellationToken);

        var entry = Assert.Single(_audit.Entries);
        Assert.Equal("hardware.report_import.consent", entry.Kind);
        Assert.Contains("\"paths_count\":2", entry.Payload, StringComparison.Ordinal);
        Assert.DoesNotContain("path\"", entry.Payload.Replace("paths_count", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_client_profile_is_versioned_per_device()
    {
        using var service = Service([]);
        var phone = new HardwareProfile("pixel-1", 7, DateTimeOffset.UnixEpoch, DeviceClass.Phone, "os_probe", [], []);

        var first = await service.RecordClientProfileAsync(Principal.System("client-report"), phone, TestContext.Current.CancellationToken);
        var second = await service.RecordClientProfileAsync(Principal.System("client-report"), phone, TestContext.Current.CancellationToken);

        Assert.Equal((1, 2), (first.Profile.Version, second.Profile.Version));
        Assert.Null(await service.CurrentAsync("server", TestContext.Current.CancellationToken));
        Assert.Equal(DeviceClass.Phone, first.Tiers.DeviceClass);
    }

    [Fact]
    public async Task With_no_profile_the_reader_says_unknown()
    {
        using var service = Service([]);

        Assert.Null(await service.CurrentAsync("server", TestContext.Current.CancellationToken));
        Assert.Null(await service.TiersAsync("server", TestContext.Current.CancellationToken));
    }
}
