using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.CredentialBroker.Wag.Tests;

public sealed class WagComponentTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Off_by_default_the_registered_issuer_refuses_as_disabled()
    {
        var services = new ServiceCollection();
        new CredentialBrokerWagComponent().AddServices(services, new ConfigurationBuilder().Build());
        using var sp = services.BuildServiceProvider();
        var result = await sp.GetRequiredService<IWagIssuer>().IssueAsync(new WagIssueRequest("a-1", "https://as.example.test"), Ct);
        Assert.Equal(WagRefusal.Disabled, result.Refusal);
    }

    [Fact]
    public void Manifest_is_a_feature_module_with_no_hard_dependencies()
    {
        var m = CredentialBrokerWagComponent.ManifestDefinition;
        Assert.Equal("credential-broker-wag", m.Id);
        Assert.Empty(m.DependsOn);
    }

    [Fact]
    public void Constants_match_the_draft()
    {
        Assert.Equal("oauth-wag+jwt", WagConstants.AssertionType);
        Assert.Equal("urn:ietf:params:oauth:grant-type:jwt-bearer", WagConstants.JwtBearerGrantType);
        Assert.Equal("urn:ietf:params:oauth:token-type:wag", WagConstants.TokenType);
        Assert.Equal("urn:ietf:params:oauth:grant-profile:wag", WagConstants.GrantProfile);
    }
}
