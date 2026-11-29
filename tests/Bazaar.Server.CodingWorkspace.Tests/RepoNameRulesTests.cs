namespace Bazaar.Server.CodingWorkspace.Tests;

public sealed class RepoNameRulesTests
{
    private static CodingWorkspaceOptions OptionsWithOwner(string owner)
    {
        var options = new CodingWorkspaceOptions();
        options.Repos.Add(new CodingRepoOptions
        {
            Id = "bazaar",
            DefaultBranch = "main",
            ClonePath = Path.Combine(Path.GetTempPath(), "bazaar-clone"),
            InstallationId = 11,
            Owner = owner,
            Name = "Bazaar",
            RepositoryId = 99,
        });
        return options;
    }

    [Theory]
    [InlineData("codex-alchemist-dev")]
    [InlineData("Bazaar")]
    [InlineData("a+b")]
    [InlineData("x.y_z")]
    public void Neutral_rule_accepts_a_plain_segment(string segment)
    {
        Assert.True(new DefaultCodingRepoNameRules().IsValidSegment(segment));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("a/b")]
    [InlineData("a b")]
    [InlineData("a\tb")]
    [InlineData("a\nb")]
    [InlineData("a\0b")]
    public void Neutral_rule_refuses_empty_separators_whitespace_and_control_characters(string? segment)
    {
        Assert.False(new DefaultCodingRepoNameRules().IsValidSegment(segment));
    }

    [Fact]
    public void Source_built_without_a_rule_uses_the_neutral_default()
    {
        // The neutral default accepts "a+b", which a GitHub rule would refuse.
        _ = new ConfiguredCodingRepoSource(OptionsWithOwner("a+b"));
    }

    [Fact]
    public void Source_built_with_a_rule_refuses_an_owner_that_rule_refuses()
    {
        Assert.Throws<InvalidOperationException>(() => new ConfiguredCodingRepoSource(OptionsWithOwner("codex-alchemist-dev"), new RefuseAll()));
    }

    private sealed class RefuseAll : ICodingRepoNameRules
    {
        public bool IsValidSegment(string? segment) => false;
    }
}
