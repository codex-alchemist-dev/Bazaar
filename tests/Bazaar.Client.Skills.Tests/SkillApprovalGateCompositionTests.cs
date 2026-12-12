using Bazaar.Client.DeviceApproval;
using Bazaar.Client.GitGui.Merge;
using Bazaar.Client.Panes.Abstractions;

namespace Bazaar.Client.Skills.Tests;

public sealed class SkillApprovalGateCompositionTests
{
    private sealed class Identity : IOwnerMergeIdentity
    {
        public Guid HumanId => SkillsViewModelTests.Owner;

        public string SignOff => "Signed-off-by: Owner <owner@example.invalid>";
    }

    [Fact]
    public void No_platform_identity_or_device_means_no_gate()
    {
        var port = new FakeSkillsPort();
        Assert.Null(new PaneModuleContext().WithSkillApprovalGate(null, new Identity(), Guid.NewGuid(), port).Get<SkillApprovalGate>());
        Assert.Null(new PaneModuleContext().WithSkillApprovalGate(null, null, null, port).Get<SkillApprovalGate>());
        Assert.Null(new PaneModuleContext().WithSkillApprovalGate(null, new Identity(), Guid.Empty, port).Get<SkillApprovalGate>());
    }
}
