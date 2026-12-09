using Bazaar.Server.Vms.Abstractions;
using Bazaar.Server.Vms.Environments;
using Bazaar.Server.Vms.Lifecycle;
using Bazaar.Server.Vms.Provisioning;
using Bazaar.Server.Vms.Tests.Lifecycle;
using Cdax.Settings;

namespace Bazaar.Server.Vms.Tests.Provisioning;

public class AgentEnvironmentProvisioningServiceTests
{
    private static readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    private sealed class Rig
    {
        public LifecycleHarness Harness { get; } = new();
        public FakeImages Images { get; } = new();
        public FakeSettings Settings { get; } = new();
        public AgentEnvironmentProvisioningService Sut { get; }

        public Rig() =>
            Sut = new AgentEnvironmentProvisioningService(Harness.Store, Images, Harness.Service, Settings, TimeProvider.System);
    }

    [Fact]
    public async Task Provisions_one_windows_and_one_linux_vm_headless_by_default()
    {
        var rig = new Rig();
        var agent = Guid.NewGuid();

        var result = await rig.Sut.ProvisionPairAsync(agent, _ct);

        Assert.True(result.Complete);
        Assert.Equal(2, result.Vms.Count);
        Assert.Contains(result.Vms, v => v.Os == VmGuestOs.Windows && v.State == VmRunState.Stopped && v.AgentId == agent);
        Assert.Contains(result.Vms, v => v.Os == VmGuestOs.Linux && v.State == VmRunState.Stopped && v.AgentId == agent);
        Assert.Equal(2, rig.Harness.Backend.Specs.Count);
        Assert.All(rig.Harness.Backend.Specs, s => Assert.False(s.Headed));
        var windows = Assert.Single(rig.Harness.Backend.Specs, s => s.Os == VmOs.Windows);
        Assert.Equal(new VmSpec(VmOs.Windows, 2, 4096, 60, null, false, agent), windows);
        var linux = Assert.Single(rig.Harness.Backend.Specs, s => s.Os == VmOs.Linux);
        Assert.Equal(new VmSpec(VmOs.Linux, 2, 2048, 30, null, false, agent), linux);
    }

    [Fact]
    public async Task Headed_vm_setting_marks_only_the_named_os()
    {
        var rig = new Rig();
        rig.Settings.Headed = HeadedVm.Linux;

        var result = await rig.Sut.ProvisionPairAsync(Guid.NewGuid(), _ct);

        Assert.True(result.Complete);
        Assert.True(Assert.Single(rig.Harness.Backend.Specs, s => s.Os == VmOs.Linux).Headed);
        Assert.False(Assert.Single(rig.Harness.Backend.Specs, s => s.Os == VmOs.Windows).Headed);
    }

    [Fact]
    public async Task A_second_call_creates_nothing()
    {
        var rig = new Rig();
        var agent = Guid.NewGuid();
        await rig.Sut.ProvisionPairAsync(agent, _ct);

        var again = await rig.Sut.ProvisionPairAsync(agent, _ct);

        Assert.True(again.Complete);
        Assert.Equal(2, again.Vms.Count);
        Assert.Equal(2, rig.Harness.Backend.CallCount("Create"));
    }

    [Fact]
    public async Task A_missing_golden_image_is_reported_and_leaves_no_row_for_that_os()
    {
        var rig = new Rig();
        rig.Images.Remove(VmOs.Windows);

        var result = await rig.Sut.ProvisionPairAsync(Guid.NewGuid(), _ct);

        var failure = Assert.Single(result.Failures);
        Assert.Equal(VmGuestOs.Windows, failure.Os);
        Assert.Equal(VmProvisionFailureReason.NoGoldenImage, failure.Reason);
        Assert.Equal(VmGuestOs.Linux, Assert.Single(result.Vms).Os);
        Assert.Equal(1, rig.Harness.Backend.CallCount("Create"));
    }

    [Fact]
    public async Task A_backend_failure_on_the_second_vm_keeps_the_first_and_reports_the_failure()
    {
        var rig = new Rig();
        rig.Harness.Backend.Hook = (op, _, _) =>
            op == "Create" && rig.Harness.Backend.CallCount("Create") == 2 ? throw new InvalidOperationException("disk full") : Task.CompletedTask;

        var result = await rig.Sut.ProvisionPairAsync(Guid.NewGuid(), _ct);

        var failure = Assert.Single(result.Failures);
        Assert.Equal(VmGuestOs.Linux, failure.Os);
        Assert.Equal(VmProvisionFailureReason.BackendFailed, failure.Reason);
        Assert.Contains("disk full", failure.Message);
        var kept = Assert.Single(result.Vms);
        Assert.Equal(VmGuestOs.Windows, kept.Os);
        Assert.Equal(VmRunState.Stopped, kept.State);
    }

    [Fact]
    public async Task A_retry_after_a_backend_failure_completes_the_pair()
    {
        var rig = new Rig();
        var agent = Guid.NewGuid();
        var fail = true;
        rig.Harness.Backend.Hook = (op, _, _) => op == "Create" && fail && rig.Harness.Backend.CallCount("Create") == 2
            ? throw new InvalidOperationException("transient")
            : Task.CompletedTask;
        await rig.Sut.ProvisionPairAsync(agent, _ct);
        fail = false;

        var retry = await rig.Sut.ProvisionPairAsync(agent, _ct);

        Assert.True(retry.Complete);
        Assert.Equal(2, retry.Vms.Count);
    }

    [Fact]
    public async Task Sizing_comes_from_the_settings()
    {
        var rig = new Rig();
        rig.Settings.Sizes[VmOs.Linux] = new VmSizing(4, 8192, 100);

        var agent = Guid.NewGuid();
        await rig.Sut.ProvisionPairAsync(agent, _ct);

        Assert.Equal(new VmSpec(VmOs.Linux, 4, 8192, 100, null, false, agent), Assert.Single(rig.Harness.Backend.Specs, s => s.Os == VmOs.Linux));
    }

    [Fact]
    public void The_vm_settings_keys_match_doc_16()
    {
        Assert.Equal("vm.headed_vm", VmSettings.HeadedVmKey.Name);
        Assert.Equal(HeadedVm.None, VmSettings.HeadedVmKey.Default);
        Assert.Equal(SettingScope.Install, VmSettings.HeadedVmKey.Scope);
        Assert.Equal(SettingRole.Operator, VmSettings.HeadedVmKey.WhoMayChange);
        Assert.Equal(7, new VmSettingContribution().Settings.Count);
        Assert.Equal((2, 4096, 60), (VmSettings.WindowsVcpuKey.Default, VmSettings.WindowsMemoryMbKey.Default, VmSettings.WindowsDiskCapGbKey.Default));
        Assert.Equal((2, 2048, 30), (VmSettings.LinuxVcpuKey.Default, VmSettings.LinuxMemoryMbKey.Default, VmSettings.LinuxDiskCapGbKey.Default));
    }

    [Fact]
    public async Task Without_a_backend_the_provisioner_reports_both_oses()
    {
        var result = await new NoBackendEnvironmentProvisioner().ProvisionPairAsync(Guid.NewGuid(), _ct);

        Assert.Empty(result.Vms);
        Assert.Equal(2, result.Failures.Count);
        Assert.All(result.Failures, f => Assert.Equal(VmProvisionFailureReason.NoBackend, f.Reason));
    }

    private sealed class FakeImages : IGoldenImageLookup
    {
        private readonly Dictionary<VmOs, GoldenImageRecord> _images = new()
        {
            [VmOs.Windows] = new(Guid.NewGuid(), VmOs.Windows, 1, "w", "0.1.0", GoldenImageState.Ready, DateTimeOffset.UnixEpoch),
            [VmOs.Linux] = new(Guid.NewGuid(), VmOs.Linux, 1, "l", "0.1.0", GoldenImageState.Ready, DateTimeOffset.UnixEpoch),
        };

        public void Remove(VmOs os) => _images.Remove(os);

        public Task<GoldenImageRecord?> GetNewestReadyGoldenImageAsync(VmOs os, CancellationToken ct = default) =>
            Task.FromResult(_images.GetValueOrDefault(os));

        public Task<GoldenImageRecord?> GetGoldenImageAsync(Guid id, CancellationToken ct = default) =>
            Task.FromResult(_images.Values.FirstOrDefault(i => i.Id == id));

        public Task<int> CountLiveChildrenAsync(Guid imageId, CancellationToken ct = default) => Task.FromResult(0);
    }

    private sealed class FakeSettings : IVmProvisioningSettings
    {
        public HeadedVm Headed { get; set; } = HeadedVm.None;

        public Dictionary<VmOs, VmSizing> Sizes { get; } = new()
        {
            [VmOs.Windows] = new VmSizing(2, 4096, 60),
            [VmOs.Linux] = new VmSizing(2, 2048, 30),
        };

        public Task<VmSizing> GetSizingAsync(VmOs os, CancellationToken ct) => Task.FromResult(Sizes[os]);

        public Task<HeadedVm> GetHeadedVmAsync(CancellationToken ct) => Task.FromResult(Headed);
    }
}
