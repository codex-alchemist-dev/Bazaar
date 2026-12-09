using Bazaar.Server.Identity.GitHubApp;

namespace Bazaar.Server.Identity.Tests.GitHubApp;

/// <summary>The shared GitHub address settings (doc 21 settings table, doc 43 section 7): defaults, enterprise roots, and fail-at-startup on a typo.</summary>
public sealed class GitHubEndpointSettingsTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void An_unset_api_root_is_github_com(string? value) =>
        Assert.Equal(GitHubEndpointSettings.DefaultApiBaseAddress, GitHubEndpointSettings.ParseApiBaseAddress(value));

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    public void An_unset_web_address_is_github_com(string? value) =>
        Assert.Equal(GitHubEndpointSettings.DefaultWebBaseAddress, GitHubEndpointSettings.ParseWebBaseAddress(value));

    [Fact]
    public void The_defaults_are_the_github_com_hosts()
    {
        Assert.Equal("https://api.github.com/", GitHubEndpointSettings.DefaultApiBaseAddress.AbsoluteUri);
        Assert.Equal("https://github.com/", GitHubEndpointSettings.DefaultWebBaseAddress.AbsoluteUri);
    }

    [Theory]
    [InlineData("https://ghe.example.org/api/v3", "https://ghe.example.org/api/v3/")]
    [InlineData("https://ghe.example.org/api/v3/", "https://ghe.example.org/api/v3/")]
    [InlineData(" http://localhost:5000 ", "http://localhost:5000/")]
    public void A_configured_root_is_used_with_a_trailing_slash(string value, string expected) =>
        Assert.Equal(expected, GitHubEndpointSettings.ParseApiBaseAddress(value).AbsoluteUri);

    [Theory]
    [InlineData("api.github.com")]
    [InlineData("ftp://ghe.example.org/")]
    [InlineData("/relative")]
    public void A_malformed_value_fails_at_startup_naming_the_key(string value)
    {
        var api = Assert.Throws<InvalidOperationException>(() => GitHubEndpointSettings.ParseApiBaseAddress(value));
        var web = Assert.Throws<InvalidOperationException>(() => GitHubEndpointSettings.ParseWebBaseAddress(value));

        Assert.Contains(GitHubEndpointSettings.ApiBaseAddressKey, api.Message, StringComparison.Ordinal);
        Assert.Contains(GitHubEndpointSettings.WebBaseAddressKey, web.Message, StringComparison.Ordinal);
    }
}
