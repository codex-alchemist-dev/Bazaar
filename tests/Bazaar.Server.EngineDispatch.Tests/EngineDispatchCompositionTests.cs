using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.EngineDispatch.Tests;

public sealed class EngineDispatchCompositionTests
{
    [Fact]
    public void Add_bazaar_engine_dispatch_registers_the_http_get_rule()
    {
        var services = new ServiceCollection();
        services.AddBazaarEngineDispatch();

        using ServiceProvider provider = services.BuildServiceProvider();

        var rule = Assert.Single(provider.GetServices<IEngineEgressRule>());
        Assert.IsType<HttpGetEgressRule>(rule);
        Assert.Equal("http_get", rule.ToolName);
    }

    [Fact]
    public void Component_registers_the_same_rules_as_the_extension()
    {
        var services = new ServiceCollection();
        new EngineDispatchComponent().AddServices(services, new ConfigurationBuilder().Build());

        using ServiceProvider provider = services.BuildServiceProvider();

        Assert.Equal(["http_get"], provider.GetServices<IEngineEgressRule>().Select(r => r.ToolName));
    }

    [Fact]
    public void Http_get_rule_allows_only_an_exact_allowlisted_host()
    {
        var rule = new HttpGetEgressRule();
        var hosts = new HashSet<string>(["example.com"], StringComparer.Ordinal);
        using var listed = JsonDocument.Parse("{\"url\":\"https://example.com/x\"}");
        using var unlisted = JsonDocument.Parse("{\"url\":\"https://evil.com/x\"}");
        using var none = JsonDocument.Parse("{}");

        Assert.True(rule.Allows(listed.RootElement, hosts));
        Assert.False(rule.Allows(unlisted.RootElement, hosts));
        Assert.False(rule.Allows(none.RootElement, hosts));
    }
}
