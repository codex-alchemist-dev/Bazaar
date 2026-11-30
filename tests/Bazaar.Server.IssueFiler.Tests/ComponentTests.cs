using Cdax.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.IssueFiler.Tests;

public class ComponentTests
{
    [Fact]
    public async Task Without_the_stores_intake_refuses_everything_as_not_configured()
    {
        var services = new ServiceCollection();
        new IssueFilerComponent().AddServices(services, new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();

        var result = await provider.GetRequiredService<IIssueSignalIntake>().SubmitAsync(
            new IssueSignal("k", "s", "fp", new SignalScope("install", "self"), Severity.Info, "x", new Dictionary<string, string>(), null, DateTimeOffset.UnixEpoch),
            Principal.System("t"),
            TestContext.Current.CancellationToken);

        Assert.Equal("not_configured", result.ReasonCode);
    }

    [Fact]
    public void Options_are_read_from_configuration_and_default_to_off()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Bazaar:IssueFiler:Enabled"] = "true",
            ["Bazaar:IssueFiler:Destination"] = "acme/repo",
            ["Bazaar:IssueFiler:DefaultMode"] = "ask",
            ["Bazaar:IssueFiler:IssuesPerDay"] = "oops",
        }).Build();
        var services = new ServiceCollection();
        new IssueFilerComponent().AddServices(services, config);
        using var provider = services.BuildServiceProvider();

        var options = provider.GetRequiredService<IOptions<IssueFilerOptions>>().Value;

        Assert.True(options.Enabled);
        Assert.Equal("acme/repo", options.Destination);
        Assert.Equal(ConsentMode.Ask, options.DefaultMode);
        Assert.Equal(20, options.IssuesPerDay);
        Assert.False(new IssueFilerOptions().Enabled);
    }
}
