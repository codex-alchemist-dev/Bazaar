using System.Text.Json;

namespace Bazaar.Server.VmEgress.Postgres.Tests;

public sealed class VmEgressSettingsTests
{
    [Fact]
    public void The_shipped_default_is_the_floor()
    {
        Assert.Equal(VmEgressOptions.ApprovalTierFloor, VmEgressSettings.AllowlistChangeApproval.Default);
    }

    [Fact]
    public void The_setting_name_is_the_documented_key()
    {
        Assert.Equal("vm.egress.allowlist_change_approval", VmEgressSettings.AllowlistChangeApproval.Name);
    }

    [Theory]
    [InlineData(VmEgressOptions.ApprovalTierFloor, true)]
    [InlineData(VmEgressOptions.ApprovalTierFloor + 1, true)]
    [InlineData(VmEgressOptions.ApprovalTierFloor - 1, false)]
    [InlineData(0, false)]
    public void Only_values_at_or_above_the_floor_are_accepted(int tier, bool accepted)
    {
        var reason = VmEgressSettings.AllowlistChangeApproval.CheckValue(JsonSerializer.SerializeToElement(tier));
        Assert.Equal(accepted, reason is null);
    }
}
