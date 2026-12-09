using Bazaar.Server.GitHub.Adapter;
using Bazaar.Server.Identity.GitHubApp;
using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.GitHub.Tests.Adapter;

/// <summary>The adapter's API root follows the shared setting unless its own section overrides it (doc 21 settings table).</summary>
public sealed class GitHubAdapterOptionsConfigurationTests
{
    private static IConfiguration Config(params (string Key, string Value)[] pairs) =>
        new ConfigurationBuilder().AddInMemoryCollection(pairs.Select(p => new KeyValuePair<string, string?>(p.Key, p.Value))).Build();

    [Fact]
    public void Nothing_set_uses_github_com() =>
        Assert.Equal(GitHubEndpointSettings.DefaultApiBaseAddress, GitHubAdapterOptions.FromConfiguration(Config()).BaseAddress);

    [Fact]
    public void A_null_configuration_uses_github_com() =>
        Assert.Equal(GitHubEndpointSettings.DefaultApiBaseAddress, GitHubAdapterOptions.FromConfiguration(null).BaseAddress);

    [Fact]
    public void The_shared_setting_moves_the_adapter()
    {
        var options = GitHubAdapterOptions.FromConfiguration(Config((GitHubEndpointSettings.ApiBaseAddressKey, "https://ghe.example.org/api/v3")));

        Assert.Equal("https://ghe.example.org/api/v3/", options.BaseAddress.AbsoluteUri);
    }

    [Fact]
    public void The_adapter_section_wins_over_the_shared_setting()
    {
        var options = GitHubAdapterOptions.FromConfiguration(Config(
            (GitHubEndpointSettings.ApiBaseAddressKey, "https://ghe.example.org/api/v3"),
            ("Bazaar:GitHub:Adapter:BaseAddress", "https://stub.example.test/")));

        Assert.Equal("https://stub.example.test/", options.BaseAddress.AbsoluteUri);
    }

    [Fact]
    public void A_malformed_shared_setting_fails_at_startup() =>
        Assert.Throws<InvalidOperationException>(() => GitHubAdapterOptions.FromConfiguration(Config((GitHubEndpointSettings.ApiBaseAddressKey, "nope"))));
}
