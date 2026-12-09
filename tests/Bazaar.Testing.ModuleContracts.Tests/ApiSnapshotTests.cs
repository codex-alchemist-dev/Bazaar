using Bazaar.Testing.ModuleContracts;

namespace Bazaar.Testing.ModuleContracts.Tests;

public sealed class ApiSnapshotTests
{
    [Fact]
    public void Render_sorts_members_and_marks_deprecated()
    {
        var snapshot = new ApiSnapshot(
            new ModuleApiVersion(1, 2, 0),
            [new ApiMember("T:Z.Last"), new ApiMember("M:A.Old", Deprecated: true), new ApiMember("T:A.First")]);

        Assert.Equal("api-version: 1.2.0\nM:A.Old [deprecated]\nT:A.First\nT:Z.Last\n", snapshot.Render());
    }

    [Fact]
    public void Parse_round_trips_the_rendered_text()
    {
        const string text = "api-version: 2.0.1\nM:A.Old [deprecated]\nT:A.First\n";

        Assert.Equal(text, ApiSnapshot.Parse(text).Render());
    }

    [Fact]
    public void Parse_rejects_a_missing_header()
    {
        Assert.Throws<FormatException>(() => ApiSnapshot.Parse("T:A.First\n"));
    }

    [Fact]
    public void Duplicate_members_are_rejected()
    {
        Assert.Throws<ArgumentException>(() =>
            new ApiSnapshot(new ModuleApiVersion(1, 0, 0), [new ApiMember("T:A"), new ApiMember("T:A")]));
    }

    [Theory]
    [InlineData("1.2")]
    [InlineData("1.2.3-beta")]
    [InlineData("a.b.c")]
    public void Version_parse_rejects_non_semver(string text)
    {
        Assert.Throws<FormatException>(() => ModuleApiVersion.Parse(text));
    }

    [Fact]
    public void Versions_order_by_major_then_minor_then_patch()
    {
        Assert.True(ModuleApiVersion.Parse("1.10.0").CompareTo(ModuleApiVersion.Parse("1.9.9")) > 0);
        Assert.True(ModuleApiVersion.Parse("2.0.0").CompareTo(ModuleApiVersion.Parse("1.99.99")) > 0);
    }
}
