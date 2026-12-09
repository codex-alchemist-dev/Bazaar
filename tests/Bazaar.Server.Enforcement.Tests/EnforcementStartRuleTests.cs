using Bazaar.Server.Enforcement;

namespace Bazaar.Server.Enforcement.Tests;

public sealed class EnforcementStartRuleTests
{
    private static EnforcementReport AllFull() =>
        new("p", "k", Enum.GetValues<EnforcedRestriction>().Select(r => RestrictionFinding.Full(r, "probe")));

    private static EnforcementReport WithDiskNone() =>
        new("p", "k", Enum.GetValues<EnforcedRestriction>().Select(r =>
            r == EnforcedRestriction.DiskCap
                ? RestrictionFinding.None(r, "no child disk")
                : RestrictionFinding.Full(r, "probe")));

    private static IReadOnlyDictionary<EnforcedRestriction, EnforcementMode> NoModes =>
        new Dictionary<EnforcedRestriction, EnforcementMode>();

    [Fact]
    public void Everything_full_starts_with_no_warnings()
    {
        var decision = EnforcementStartRule.Evaluate(AllFull(), new InstanceUse(true, true), NoModes);
        Assert.True(decision.Allowed);
        Assert.Empty(decision.Warnings);
        Assert.Empty(decision.Refusals);
    }

    [Fact]
    public void A_gap_under_warn_starts_and_is_reported()
    {
        var decision = EnforcementStartRule.Evaluate(WithDiskNone(), new InstanceUse(false, false), NoModes);
        Assert.True(decision.Allowed);
        Assert.Single(decision.Warnings);
        Assert.Equal(EnforcedRestriction.DiskCap, decision.Warnings[0].Restriction);
    }

    [Fact]
    public void A_gap_the_operator_marked_refuse_blocks_the_start()
    {
        var modes = new Dictionary<EnforcedRestriction, EnforcementMode> { [EnforcedRestriction.DiskCap] = EnforcementMode.Refuse };
        var decision = EnforcementStartRule.Evaluate(WithDiskNone(), new InstanceUse(false, false), modes);
        Assert.False(decision.Allowed);
        Assert.Single(decision.Refusals);
    }

    [Fact]
    public void Egress_gap_blocks_when_the_instance_has_network_even_under_warn()
    {
        var report = new EnforcementReport("p", "k",
        [
            RestrictionFinding.None(EnforcedRestriction.DefaultDenyEgress, "no egress control"),
            RestrictionFinding.Full(EnforcedRestriction.ProxyOnlyPath, "probe"),
            RestrictionFinding.Full(EnforcedRestriction.NoDirectDns, "probe"),
        ]);
        Assert.False(EnforcementStartRule.Evaluate(report, new InstanceUse(true, false), NoModes).Allowed);
    }

    [Fact]
    public void Egress_gap_is_not_evaluated_when_the_instance_has_no_network()
    {
        var report = new EnforcementReport("p", "k",
        [
            RestrictionFinding.None(EnforcedRestriction.DefaultDenyEgress, "no egress control"),
        ]);
        var decision = EnforcementStartRule.Evaluate(report, new InstanceUse(false, false), NoModes);
        Assert.True(decision.Allowed);
        Assert.DoesNotContain(decision.Warnings, f => f.Restriction == EnforcedRestriction.DefaultDenyEgress);
    }

    [Fact]
    public void Mount_gap_blocks_when_the_instance_has_mounts()
    {
        var report = new EnforcementReport("p", "k",
        [
            RestrictionFinding.Partial(EnforcedRestriction.MountsLimitedToDeclared, "no read-back"),
        ]);
        Assert.False(EnforcementStartRule.Evaluate(report, new InstanceUse(false, true), NoModes).Allowed);
        Assert.True(EnforcementStartRule.Evaluate(report, new InstanceUse(false, false), NoModes).Allowed);
    }

    [Fact]
    public void An_unreporting_provider_blocks_a_network_instance_and_warns_otherwise()
    {
        var unreported = EnforcementReport.Unreported("legacy", "vm");
        Assert.False(EnforcementStartRule.Evaluate(unreported, new InstanceUse(true, false), NoModes).Allowed);
        Assert.True(EnforcementStartRule.Evaluate(unreported, new InstanceUse(false, false), NoModes).Allowed);
    }
}
