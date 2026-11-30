using System.Text.Json;
using Cdax.Core;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.ResourceLedger.Tests;

/// <summary>Capacity planning from a profile (doc 74 section 6.2).</summary>
public sealed class CapacityPlannerTests
{
    private const long _gb = 1024L * 1024 * 1024;

    private static PoolCapacity Find(IReadOnlyList<PoolCapacity> plan, ResourceKind kind, string? key = null) =>
        plan.Single(p => p.Pool.Kind == kind && (key is null || p.Pool.DeviceKey == key));

    private static HardwareProfileBuilder Full() => new();

    [Fact]
    public void Headroom_rules_apply_to_vram_ram_and_threads()
    {
        var plan = CapacityPlanner.Plan(Full().Build(), new CapacityInputs());

        var vram = Find(plan, ResourceKind.VramMb);
        Assert.Equal(8192 - 819, vram.CapacityUnits);
        Assert.Equal(819, vram.HeadroomUnits);
        Assert.Equal(32 * 1024 - 4096, Find(plan, ResourceKind.RamMb).CapacityUnits);
        var cpu = Find(plan, ResourceKind.VCpu);
        Assert.Equal(14, cpu.CapacityUnits);
        Assert.Equal(2.0m, cpu.Overcommit);
    }

    [Fact]
    public void Small_vram_keeps_the_512_mb_minimum_headroom()
    {
        var plan = CapacityPlanner.Plan(Full().WithVram(2 * _gb).Build(), new CapacityInputs());

        Assert.Equal(2048 - 512, Find(plan, ResourceKind.VramMb).CapacityUnits);
    }

    [Fact]
    public void A_missing_or_integrated_gpu_makes_no_pool_so_a_reserve_fails_closed()
    {
        Assert.DoesNotContain(CapacityPlanner.Plan(Full().WithVram(null).Build(), new CapacityInputs()), p => p.Pool.Kind == ResourceKind.VramMb);
        Assert.DoesNotContain(CapacityPlanner.Plan(Full().Integrated().Build(), new CapacityInputs()), p => p.Pool.Kind == ResourceKind.VramMb);
        Assert.Empty(CapacityPlanner.Plan(null, new CapacityInputs()));
    }

    [Fact]
    public void A_pin_can_only_lower_a_measured_capacity_and_sets_a_pool_when_nothing_was_measured()
    {
        var key = "gpu:pci:10de:2786";
        var lower = new CapacityInputs { Pins = new Dictionary<PoolId, long> { [new PoolId(ResourceKind.VramMb, key)] = 1000 } };
        var higher = new CapacityInputs { Pins = new Dictionary<PoolId, long> { [new PoolId(ResourceKind.VramMb, key)] = 99999 } };
        var fresh = new CapacityInputs { Pins = new Dictionary<PoolId, long> { [new PoolId(ResourceKind.DiskMb, "disk:c")] = 500 } };

        Assert.Equal(1000, Find(CapacityPlanner.Plan(Full().Build(), lower), ResourceKind.VramMb, key).CapacityUnits);
        Assert.Equal(8192 - 819, Find(CapacityPlanner.Plan(Full().Build(), higher), ResourceKind.VramMb, key).CapacityUnits);
        Assert.Equal(500, Find(CapacityPlanner.Plan(null, fresh), ResourceKind.DiskMb).CapacityUnits);
    }

    [Fact]
    public void Extra_headroom_only_reduces_capacity_and_never_below_zero()
    {
        var inputs = new CapacityInputs { ExtraHeadroom = new Dictionary<ResourceKind, long> { [ResourceKind.RamMb] = 1000, [ResourceKind.VCpu] = 100 } };

        var plan = CapacityPlanner.Plan(Full().Build(), inputs);

        Assert.Equal(32 * 1024 - 4096 - 1000, Find(plan, ResourceKind.RamMb).CapacityUnits);
        Assert.Equal(0, Find(plan, ResourceKind.VCpu).CapacityUnits);
    }

    private sealed class HardwareProfileBuilder
    {
        private long? _vram = 8 * _gb;
        private bool _discrete = true;

        public HardwareProfileBuilder WithVram(long? bytes)
        {
            _vram = bytes;
            return this;
        }

        public HardwareProfileBuilder Integrated()
        {
            _discrete = false;
            return this;
        }

        public Bazaar.Server.HardwareProbe.HardwareProfile Build()
        {
            var facts = new List<Bazaar.Server.HardwareProbe.MergedFact>
            {
                Fact(Bazaar.Server.HardwareProbe.FacetKind.Memory, "memory:0", "total_bytes", (32 * _gb).ToString(System.Globalization.CultureInfo.InvariantCulture)),
                Fact(Bazaar.Server.HardwareProbe.FacetKind.Cpu, "cpu:0", "logical_threads", "16"),
                Fact(Bazaar.Server.HardwareProbe.FacetKind.Gpu, "gpu:pci:10de:2786", "discrete", _discrete ? "true" : "false"),
            };
            if (_vram is not null)
            {
                facts.Add(Fact(Bazaar.Server.HardwareProbe.FacetKind.Gpu, "gpu:pci:10de:2786", "vram_bytes", _vram.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            }

            return new Bazaar.Server.HardwareProbe.HardwareProfile("server", 3, DateTimeOffset.UnixEpoch, Bazaar.Server.HardwareProbe.DeviceClass.Server, "test", facts, []);
        }

        private static Bazaar.Server.HardwareProbe.MergedFact Fact(Bazaar.Server.HardwareProbe.FacetKind kind, string key, string attr, string value) =>
            new(kind, key, attr, value, "test", Bazaar.Server.HardwareProbe.ClaimConfidence.Reported);
    }
}

/// <summary>Settings, manifest, policy and the component's registrations.</summary>
public sealed class ManifestSettingsTests
{
    private static readonly SettingActor _operator = new(Cdax.Core.Principal.System("setup.plan"), SettingRole.Operator);

    [Fact]
    public void The_manifest_matches_the_doc()
    {
        var m = ResourceLedgerComponent.ManifestDefinition;

        Assert.Equal("resource-ledger", m.Id);
        Assert.Equal(ComponentKind.Feature, m.Kind);
        Assert.False(m.EnabledByDefault);
        Assert.Equal(["hardware-probe"], m.DependsOn);
        Assert.Equal("resource_ledger", m.MigrationNamespace);
        Assert.False(string.IsNullOrWhiteSpace(m.Description));
        Assert.NotEmpty(m.TagList);
    }

    [Fact]
    public void The_migrations_are_embedded_under_the_component_namespace()
    {
        var names = typeof(ResourceLedgerComponent).Assembly.GetManifestResourceNames().Where(n => n.EndsWith(".sql", StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToArray();

        Assert.Equal(3, names.Length);
        Assert.All(names, n => Assert.Contains("resource_ledger", n, StringComparison.Ordinal));
    }

    [Fact]
    public void The_defaults_are_the_safe_ones()
    {
        Assert.Equal(120, LedgerSettings.LeaseTtlSeconds.Default);
        Assert.False(LedgerSettings.QueueEnabled.Default);
        Assert.Equal(2.0m, LedgerSettings.VcpuOvercommit.Default);
        Assert.True(LedgerSettings.CapabilityCheckOnStart.Default);
        Assert.All(LedgerSettings.All, s => Assert.Equal(SettingScope.Install, s.Scope));
        Assert.Equal(LedgerSettings.All.Count, LedgerSettings.All.Select(s => s.Name).Distinct().Count());
        Assert.Equal(6, LedgerSettings.Headroom.Count);
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("false", false)]
    public void The_start_check_cannot_be_turned_off(string json, bool accepted)
    {
        using var doc = JsonDocument.Parse(json);

        Assert.Equal(accepted, LedgerSettings.CapabilityCheckOnStart.Evaluate(_operator, doc.RootElement).Outcome == SettingWriteOutcome.Accepted);
    }

    [Theory]
    [InlineData("""{"vram_mb|gpu:pci:10de:2786": 8192}""", true)]
    [InlineData("""{"bogus|x": 1}""", false)]
    [InlineData("""{"vram_mb|x": -1}""", false)]
    [InlineData("""{"vram_mb|": 1}""", false)]
    [InlineData("""[1]""", false)]
    public void Static_capacity_pins_are_validated(string json, bool valid)
    {
        Assert.Equal(valid, LedgerSettings.ParseStaticCapacity(json).Error is null);
    }

    [Fact]
    public void Empty_static_capacity_is_no_pins()
    {
        var (pins, error) = LedgerSettings.ParseStaticCapacity(string.Empty);

        Assert.Null(error);
        Assert.Empty(pins);
    }

    [Fact]
    public void Raising_overcommit_above_the_shipped_value_needs_approval_and_lowering_does_not()
    {
        using var high = JsonDocument.Parse("3.0");
        using var low = JsonDocument.Parse("1.5");

        Assert.Equal(SettingWriteOutcome.PendingApproval, LedgerSettings.VcpuOvercommit.Evaluate(_operator, high.RootElement).Outcome);
        Assert.Equal(SettingWriteOutcome.Accepted, LedgerSettings.VcpuOvercommit.Evaluate(_operator, low.RootElement).Outcome);
    }

    [Fact]
    public void The_component_registers_diagnostic_and_capability_services_but_no_ledger()
    {
        var services = new ServiceCollection();
        new ResourceLedgerComponent().AddServices(services, new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();

        Assert.Same(provider.GetRequiredService<LiveDiagnostic>(), provider.GetRequiredService<IDiagnosticSink>());
        Assert.Same(provider.GetRequiredService<ActualPathRegistry>(), provider.GetRequiredService<IActualPathReporter>());
        Assert.Equal(6, provider.GetServices<ICapabilityCheck>().Count());
        Assert.Null(provider.GetService<IResourceLedger>());
    }

    [Fact]
    public async Task Health_is_not_wired_without_a_ledger()
    {
        var services = new ServiceCollection();
        new ResourceLedgerComponent().AddServices(services, new ConfigurationBuilder().Build());
        await using var provider = services.BuildServiceProvider();
        var health = provider.GetServices<Cdax.Kodo.Modules.IModuleHealth>().Single(h => h.ModuleId == "resource-ledger");

        var readiness = await health.ReadinessAsync(TestContext.Current.CancellationToken);

        Assert.NotEqual(Cdax.Kodo.Modules.HealthStatus.Pass, readiness.Status);
    }

    [Fact]
    public async Task The_fixed_policy_returns_defaults_when_none_is_given()
    {
        var policy = await new FixedLedgerPolicy().GetAsync(TestContext.Current.CancellationToken);

        Assert.Equal(TimeSpan.FromSeconds(120), policy.DefaultTtl);
        Assert.False(policy.QueueEnabled);
    }
}
