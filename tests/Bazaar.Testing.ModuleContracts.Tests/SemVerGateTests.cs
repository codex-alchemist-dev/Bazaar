using Bazaar.Testing.ModuleContracts;

namespace Bazaar.Testing.ModuleContracts.Tests;

public sealed class SemVerGateTests
{
    private static ApiSnapshot Snap(string version, params ApiMember[] members) =>
        new(ModuleApiVersion.Parse(version), members);

    private static readonly ApiMember Kept = new("T:A.Kept");

    [Fact]
    public void Identical_surface_with_patch_bump_passes()
    {
        var problems = SemVerGate.Check(Snap("1.0.0", Kept), Snap("1.0.1", Kept));

        Assert.Empty(problems);
    }

    [Fact]
    public void Breaking_removal_without_major_bump_fails()
    {
        var previous = Snap("1.0.0", Kept, new ApiMember("M:A.Gone", Deprecated: true));
        var current = Snap("1.1.0", Kept);

        var problems = SemVerGate.Check(previous, current);

        Assert.Contains(problems, p => p.Contains("needs a major bump", StringComparison.Ordinal));
    }

    [Fact]
    public void Breaking_removal_with_major_bump_passes_when_deprecated_first()
    {
        var previous = Snap("1.4.0", Kept, new ApiMember("M:A.Gone", Deprecated: true));
        var current = Snap("2.0.0", Kept);

        Assert.Empty(SemVerGate.Check(previous, current));
    }

    [Fact]
    public void Removal_without_prior_deprecation_fails_even_with_major_bump()
    {
        var previous = Snap("1.4.0", Kept, new ApiMember("M:A.Gone"));
        var current = Snap("2.0.0", Kept);

        var problems = SemVerGate.Check(previous, current);

        Assert.Contains(problems, p => p.Contains("without a prior deprecation mark", StringComparison.Ordinal));
    }

    [Fact]
    public void Addition_under_a_patch_bump_fails()
    {
        var problems = SemVerGate.Check(Snap("1.0.0", Kept), Snap("1.0.1", Kept, new ApiMember("T:A.New")));

        Assert.Contains(problems, p => p.Contains("at least a minor bump", StringComparison.Ordinal));
    }

    [Fact]
    public void Addition_under_a_minor_bump_passes()
    {
        var problems = SemVerGate.Check(Snap("1.0.0", Kept), Snap("1.1.0", Kept, new ApiMember("T:A.New")));

        Assert.Empty(problems);
    }

    [Fact]
    public void Changed_surface_with_unchanged_version_fails()
    {
        var problems = SemVerGate.Check(Snap("1.0.0", Kept), Snap("1.0.0", Kept, new ApiMember("T:A.New")));

        Assert.Contains(problems, p => p.Contains("stayed at", StringComparison.Ordinal));
    }

    [Fact]
    public void Version_going_backwards_fails()
    {
        var problems = SemVerGate.Check(Snap("1.2.0", Kept), Snap("1.1.0", Kept));

        Assert.Contains(problems, p => p.Contains("went backwards", StringComparison.Ordinal));
    }

    [Fact]
    public void Diff_reports_newly_deprecated_members()
    {
        var diff = ApiDiff.Compare(Snap("1.0.0", Kept), Snap("1.1.0", new ApiMember("T:A.Kept", Deprecated: true)));

        Assert.Single(diff.NewlyDeprecated);
        Assert.Empty(diff.Removed);
        Assert.Empty(diff.Added);
    }
}
