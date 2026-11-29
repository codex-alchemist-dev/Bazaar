using Bazaar.Server.Vms.Lifecycle;

namespace Bazaar.Server.Vms.Tests.Lifecycle;

/// <summary>The choice of the legacy backend key. No I/O: the choice takes only the configured keys.</summary>
public sealed class VmBackendBackfillChoiceTests
{
    [Fact]
    public void The_legacy_order_is_hyperv_then_kvm_then_windows_sandbox()
    {
        Assert.Equal<string>([VmBackendKeys.HyperV, VmBackendKeys.Kvm, VmBackendKeys.WindowsSandbox], VmBackendBackfill.LegacyOrder);
    }

    [Fact]
    public void Each_single_configured_backend_is_chosen()
    {
        Assert.Equal(VmBackendKeys.HyperV, VmBackendBackfill.LegacyBackendKey([VmBackendKeys.HyperV]));
        Assert.Equal(VmBackendKeys.Kvm, VmBackendBackfill.LegacyBackendKey([VmBackendKeys.Kvm]));
        Assert.Equal(VmBackendKeys.WindowsSandbox, VmBackendBackfill.LegacyBackendKey([VmBackendKeys.WindowsSandbox]));
    }

    [Theory]
    [InlineData("hyperv", "kvm", "hyperv")]
    [InlineData("kvm", "hyperv", "hyperv")]
    [InlineData("hyperv", "windows-sandbox", "hyperv")]
    [InlineData("windows-sandbox", "hyperv", "hyperv")]
    [InlineData("kvm", "windows-sandbox", "kvm")]
    [InlineData("windows-sandbox", "kvm", "kvm")]
    public void The_first_configured_backend_in_the_legacy_order_wins_whatever_the_input_order(string first, string second, string expected)
    {
        Assert.Equal(expected, VmBackendBackfill.LegacyBackendKey([first, second]));
    }

    [Fact]
    public void With_all_three_configured_hyperv_wins()
    {
        Assert.Equal(VmBackendKeys.HyperV, VmBackendBackfill.LegacyBackendKey([VmBackendKeys.WindowsSandbox, VmBackendKeys.Kvm, VmBackendKeys.HyperV]));
    }

    [Fact]
    public void No_configured_backend_gives_no_key()
    {
        Assert.Null(VmBackendBackfill.LegacyBackendKey([]));
    }

    [Fact]
    public void Keys_that_are_not_backends_are_ignored()
    {
        Assert.Null(VmBackendBackfill.LegacyBackendKey(["vmware", "HyperV"]));
        Assert.Equal(VmBackendKeys.Kvm, VmBackendBackfill.LegacyBackendKey(["vmware", VmBackendKeys.Kvm]));
    }

    [Fact]
    public void Key_matching_is_ordinal()
    {
        Assert.Null(VmBackendBackfill.LegacyBackendKey(["KVM"]));
    }
}
