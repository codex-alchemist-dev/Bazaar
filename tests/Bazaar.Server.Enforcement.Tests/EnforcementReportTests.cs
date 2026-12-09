using Bazaar.Server.Enforcement;

namespace Bazaar.Server.Enforcement.Tests;

public sealed class EnforcementReportTests
{
    [Fact]
    public void Full_requires_a_named_probe()
    {
        Assert.Throws<ArgumentException>(() => RestrictionFinding.Full(EnforcedRestriction.MemoryCap, " "));
        var finding = RestrictionFinding.Full(EnforcedRestriction.MemoryCap, "guest-memory-readback");
        Assert.Equal(EnforcementLevel.Full, finding.Level);
        Assert.Equal("guest-memory-readback", finding.Probe);
        Assert.Null(finding.Text);
    }

    [Fact]
    public void Partial_and_None_require_text()
    {
        Assert.Throws<ArgumentException>(() => RestrictionFinding.Partial(EnforcedRestriction.DiskCap, ""));
        Assert.Throws<ArgumentException>(() => RestrictionFinding.None(EnforcedRestriction.DiskCap, " "));
        Assert.Equal("gap", RestrictionFinding.Partial(EnforcedRestriction.DiskCap, "gap").Text);
        Assert.Equal(EnforcementLevel.None, RestrictionFinding.None(EnforcedRestriction.DiskCap, "why").Level);
    }

    [Fact]
    public void A_restriction_reported_twice_is_refused()
    {
        var findings = new[]
        {
            RestrictionFinding.None(EnforcedRestriction.DiskCap, "a"),
            RestrictionFinding.Full(EnforcedRestriction.DiskCap, "probe"),
        };
        Assert.Throws<ArgumentException>(() => new EnforcementReport("p", "k", findings));
    }

    [Fact]
    public void An_absent_restriction_reads_as_none()
    {
        var report = new EnforcementReport("p", "k",
        [
            RestrictionFinding.Full(EnforcedRestriction.MemoryCap, "probe"),
        ]);
        Assert.Equal(EnforcementLevel.Full, report.LevelOf(EnforcedRestriction.MemoryCap));
        Assert.Equal(EnforcementLevel.None, report.LevelOf(EnforcedRestriction.DiskCap));
    }

    [Fact]
    public void An_unreporting_provider_is_all_none()
    {
        var report = EnforcementReport.Unreported("legacy", "vm");
        foreach (var restriction in Enum.GetValues<EnforcedRestriction>())
        {
            Assert.Equal(EnforcementLevel.None, report.LevelOf(restriction));
            Assert.NotNull(report.Findings[restriction].Text);
        }
    }
}
