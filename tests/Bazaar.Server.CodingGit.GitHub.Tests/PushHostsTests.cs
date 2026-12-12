using Bazaar.Server.CodingGit.GitHub;
using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.CodingGit.GitHub.Tests;

/// <summary>The push origin allow-list follows the operator's web address (doc 21, "Push origin" [PROPOSED]).</summary>
public sealed class PushHostsTests
{
    private static IConfiguration Config(string? web) => new ConfigurationBuilder()
        .AddInMemoryCollection(web is null ? [] : new Dictionary<string, string?> { ["Bazaar:GitHub:WebBaseAddress"] = web })
        .Build();

    [Fact]
    public void Unset_means_github_com_only() =>
        Assert.Equal(["github.com"], CodingGitHubServiceCollectionExtensions.PushHostsFor(Config(null)));

    [Fact]
    public void An_enterprise_web_address_names_its_host() =>
        Assert.Equal(["ghe.example.test"], CodingGitHubServiceCollectionExtensions.PushHostsFor(Config("https://ghe.example.test/")));

    [Fact]
    public void The_default_address_is_github_com() =>
        Assert.Equal(["github.com"], CodingGitHubServiceCollectionExtensions.PushHostsFor(Config("https://github.com/")));
}
