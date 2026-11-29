using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.CodingWorkspace.GitHub.Tests;

public sealed class GitHubCodingRepoNameRulesTests
{
    [Theory]
    [InlineData("codex-alchemist-dev")]
    [InlineData("Bazaar")]
    [InlineData("a.b_c-1")]
    [InlineData("x")]
    public void Accepts_GitHub_owner_and_name_characters(string segment)
    {
        Assert.True(new GitHubCodingRepoNameRules().IsValidSegment(segment));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("a/b")]
    [InlineData("a b")]
    [InlineData("a+b")]
    [InlineData("a\n")]
    [InlineData("é")]
    public void Refuses_anything_outside_the_GitHub_character_set(string? segment)
    {
        Assert.False(new GitHubCodingRepoNameRules().IsValidSegment(segment));
    }

    [Fact]
    public void Refuses_a_segment_longer_than_100_characters()
    {
        Assert.True(new GitHubCodingRepoNameRules().IsValidSegment(new string('a', 100)));
        Assert.False(new GitHubCodingRepoNameRules().IsValidSegment(new string('a', 101)));
    }

    [Fact]
    public void Provider_rule_wins_over_the_neutral_default_in_either_registration_order()
    {
        var providerFirst = new ServiceCollection();
        providerFirst.AddBazaarCodingWorkspaceGitHub();
        providerFirst.AddBazaarCodingWorkspace();
        using var first = providerFirst.BuildServiceProvider();

        var neutralFirst = new ServiceCollection();
        neutralFirst.AddBazaarCodingWorkspace();
        neutralFirst.AddBazaarCodingWorkspaceGitHub();
        using var second = neutralFirst.BuildServiceProvider();

        Assert.IsType<GitHubCodingRepoNameRules>(first.GetRequiredService<ICodingRepoNameRules>());
        Assert.IsType<GitHubCodingRepoNameRules>(second.GetRequiredService<ICodingRepoNameRules>());
    }

    [Fact]
    public void Coding_source_resolved_with_the_provider_refuses_an_owner_the_provider_refuses()
    {
        var services = new ServiceCollection();
        services.AddBazaarCodingWorkspaceGitHub();
        services.AddBazaarCodingWorkspace(options => options.Repos.Add(new CodingRepoOptions
        {
            Id = "bazaar",
            DefaultBranch = "main",
            ClonePath = Path.Combine(Path.GetTempPath(), "bazaar-clone"),
            InstallationId = 11,
            Owner = "a+b",
            Name = "Bazaar",
            RepositoryId = 99,
        }));
        using var provider = services.BuildServiceProvider();

        Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<ICodingRepoSource>());
    }
}
