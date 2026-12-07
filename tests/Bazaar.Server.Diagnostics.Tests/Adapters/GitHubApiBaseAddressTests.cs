using Bazaar.Server.Diagnostics.Adapters;
using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.Diagnostics.Tests.Adapters;

/// <summary>The crash filer's GitHub API root comes from configuration, defaulting to github.com, and a malformed value fails at startup.</summary>
public sealed class GitHubApiBaseAddressTests
{
    private static IConfiguration Config(params (string Key, string? Value)[] pairs) =>
        new ConfigurationBuilder().AddInMemoryCollection(pairs.Select(p => new KeyValuePair<string, string?>(p.Key, p.Value))).Build();

    [Fact]
    public void An_unset_key_uses_github_com()
    {
        Assert.Equal(new Uri("https://api.github.com/"), DiagnosticsModule.GitHubApiBaseAddress(Config()));
        Assert.Equal(new Uri("https://api.github.com/"), DiagnosticsModule.GitHubApiBaseAddress(Config((DiagnosticsModule.GitHubApiBaseAddressKey, "  "))));
    }

    [Fact]
    public void A_configured_enterprise_root_is_used_instead_of_github_com()
    {
        var uri = DiagnosticsModule.GitHubApiBaseAddress(Config((DiagnosticsModule.GitHubApiBaseAddressKey, "https://ghe.example.org/api/v3/")));

        Assert.Equal(new Uri("https://ghe.example.org/api/v3/"), uri);
    }

    [Fact]
    public void A_malformed_or_non_http_value_fails_at_startup()
    {
        Assert.Throws<InvalidOperationException>(() => DiagnosticsModule.GitHubApiBaseAddress(Config((DiagnosticsModule.GitHubApiBaseAddressKey, "api.github.com"))));
        Assert.Throws<InvalidOperationException>(() => DiagnosticsModule.GitHubApiBaseAddress(Config((DiagnosticsModule.GitHubApiBaseAddressKey, "ftp://ghe.example.org/"))));
    }
}
