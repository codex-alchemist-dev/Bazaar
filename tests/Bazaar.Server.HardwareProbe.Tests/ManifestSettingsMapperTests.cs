using Bazaar.Degradation;
using System.Text.Json;
using Bazaar.Contracts.HardwareProbe;
using Cdax.Core;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using static Bazaar.Server.HardwareProbe.Tests.Claims;

namespace Bazaar.Server.HardwareProbe.Tests;

/// <summary>Manifest, settings and wire mapping of the hardware probe module.</summary>
public sealed class ManifestSettingsMapperTests
{
    private static readonly SettingActor _operator = new(Principal.User("setup-plan"), SettingRole.Operator);

    [Fact]
    public void The_manifest_matches_the_doc()
    {
        var m = HardwareProbeComponent.ManifestDefinition;

        Assert.Equal("hardware-probe", m.Id);
        Assert.Equal(ComponentKind.Feature, m.Kind);
        Assert.True(m.EnabledByDefault); // owner, 2026-12-06: on by default
        Assert.Empty(m.DependsOn);
        Assert.Equal(["kodo", "audit", "degradation"], m.Soft);
        Assert.Equal("hardware_probe", m.MigrationNamespace);
        Assert.False(string.IsNullOrWhiteSpace(m.Description));
        Assert.NotEmpty(m.TagList);
    }

    [Fact]
    public void The_migrations_are_embedded_under_the_component_namespace()
    {
        var names = typeof(HardwareProbeComponent).Assembly.GetManifestResourceNames().Where(n => n.EndsWith(".sql", StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToArray();

        Assert.Equal(2, names.Length);
        Assert.All(names, n => Assert.Contains("hardware_probe", n, StringComparison.Ordinal));
        Assert.Contains("0001_profile.sql", names[0], StringComparison.Ordinal);
        Assert.Contains("0002_drift.sql", names[1], StringComparison.Ordinal);
    }

    [Fact]
    public void The_component_registers_the_service_and_the_reader_resolves_to_it()
    {
        var services = new ServiceCollection();
        new HardwareProbeComponent().AddServices(services, new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();

        Assert.Same(provider.GetRequiredService<HardwareProbeService>(), provider.GetRequiredService<IHardwareProfileReader>());
        Assert.NotNull(provider.GetRequiredService<IHardwareTierSource>());
    }

    [Fact]
    public async Task With_no_database_the_profile_store_refuses_a_save_reads_nothing_and_reports_the_missing_database()
    {
        var parts = new RecordingParts();
        var services = new ServiceCollection();
        services.AddSingleton<IDegradedParts>(parts);
        new HardwareProbeComponent().AddServices(services, new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();
        var ct = TestContext.Current.CancellationToken;

        var store = Assert.IsType<UnavailableHardwareProfileStore>(provider.GetRequiredService<IHardwareProfileStore>());
        Assert.Null(await store.LatestAsync("server", ct));
        Assert.Empty(await store.OpenDriftAsync(ct));
        Assert.Empty(await store.OverridesAsync("server", ct));
        await Assert.ThrowsAsync<PartUnavailableException>(() => store.SetOverrideAsync("server", HardwareAxis.Compute, null, ct));
        Assert.Equal("hardware-probe:profile-store", store.Part.Name);
        Assert.Contains("database", Assert.Single(parts.Snapshot()).Reason);
    }

    [Fact]
    public async Task Health_is_not_wired_until_a_profile_exists_then_passes()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IHardwareProfileStore, ProcessLocalHardwareProfileStore>();
        new HardwareProbeComponent().AddServices(services, new ConfigurationBuilder().Build());
        services.AddSingleton<IHardwareFacetProvider>(new FakeProvider("p", Result(C(FacetKind.Cpu, HardwareFacts.CpuKey, HardwareFacts.LogicalThreads, "8", "p", ClaimConfidence.Reported))));
        await using var provider = services.BuildServiceProvider();
        var health = provider.GetServices<Cdax.Kodo.Modules.IModuleHealth>().Single(h => h.ModuleId == "hardware-probe");

        var before = await health.ReadinessAsync(TestContext.Current.CancellationToken);
        await provider.GetRequiredService<HardwareProbeService>().ProbeAsync(Principal.System("t"), DeviceClass.Server, TestContext.Current.CancellationToken);
        var after = await health.ReadinessAsync(TestContext.Current.CancellationToken);

        Assert.NotEqual(Cdax.Kodo.Modules.HealthStatus.Pass, before.Status);
        Assert.Equal(Cdax.Kodo.Modules.HealthStatus.Pass, after.Status);
    }

    [Fact]
    public void The_settings_have_the_documented_names_defaults_and_scope()
    {
        var names = new HardwareProbeSettingContribution().Settings.Select(s => s.Name).Order(StringComparer.Ordinal).ToArray();

        Assert.Equal(
        [
            "hardware.drift.notify_severity", "hardware.report_import.enabled", "hardware.report_import.paths", "hardware.reprobe_hours",
            "hardware.tier.override.accelerator", "hardware.tier.override.compute", "hardware.tier.override.graphics",
            "hardware.tier.override.memory", "hardware.tier.override.storage", "hardware.tier.override.virtualization",
        ], names);
        Assert.Equal(24, HardwareSettings.ReprobeHours.Default);
        Assert.False(HardwareSettings.ReportImportEnabled.Default);
        Assert.Empty(HardwareSettings.ReportImportPaths.Default);
        Assert.Equal(DriftSeverity.Warn, HardwareSettings.DriftNotifySeverity.Default);
        Assert.All(HardwareSettings.TierOverrides, k => Assert.Equal(TierOverride.None, k.Default));
        Assert.All(HardwareSettings.All, s => Assert.Equal(SettingScope.Install, s.Scope));
    }

    [Theory]
    [InlineData("0", true)]
    [InlineData("24", true)]
    [InlineData("-1", false)]
    [InlineData("9000", false)]
    public void Reprobe_hours_is_bounded(string json, bool accepted)
    {
        using var doc = JsonDocument.Parse(json);

        var result = HardwareSettings.ReprobeHours.Evaluate(_operator, doc.RootElement);

        Assert.Equal(accepted, result.Outcome == SettingWriteOutcome.Accepted);
    }

    [Theory]
    [InlineData("""["/home/me/Documents"]""", true)]
    [InlineData("""[""]""", false)]
    [InlineData("""["/a/../etc"]""", false)]
    [InlineData("""["C:\\x\\..\\y"]""", false)]
    public void Report_import_paths_are_checked(string json, bool accepted)
    {
        using var doc = JsonDocument.Parse(json);

        Assert.Equal(accepted, HardwareSettings.ReportImportPaths.Evaluate(_operator, doc.RootElement).Outcome == SettingWriteOutcome.Accepted);
    }

    [Fact]
    public void The_dto_round_trip_keeps_facts_and_drops_unknown_kinds_with_a_note()
    {
        var dto = new HardwareProfileDto("pixel-1", 2, DateTimeOffset.UnixEpoch, "phone", "os_probe",
        [
            new HardwareFactDto("gpu", "gpu:x", "vram_bytes", "1", "vulkan.heap", "reported"),
            new HardwareFactDto("toaster", "t:0", "watts", "9", "x", "reported"),
            new HardwareFactDto("cpu", "cpu:0", "model", "m", "x", "certain"),
        ], ["lspci.missing"]);

        var profile = HardwareDtoMapper.FromDto(dto)!;
        var back = HardwareDtoMapper.ToDto(profile);

        Assert.Equal(DeviceClass.Phone, profile.DeviceClass);
        Assert.Single(profile.Facts);
        Assert.Equal(2, profile.Notes.Count(n => n.Code == "fact.dropped"));
        Assert.Equal("reported", Assert.Single(back.Facts).Confidence);
        Assert.Contains("lspci.missing", back.Notes);
    }

    [Fact]
    public void An_unknown_device_class_is_refused()
    {
        Assert.Null(HardwareDtoMapper.FromDto(new HardwareProfileDto("d", 1, DateTimeOffset.UnixEpoch, "toaster", "os_probe", [], [])));
    }

    private sealed class RecordingParts : IDegradedParts
    {
        private readonly List<DegradedPart> _parts = [];

        public void Report(string moduleId, string part, IReadOnlyList<string> missing) => _parts.Add(new DegradedPart(moduleId, part, missing));

        public IReadOnlyList<DegradedPart> Snapshot() => _parts;
    }
}
