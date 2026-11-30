using Bazaar.Server.Fun.Sidewalk;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Fun.Tests;

public sealed class FunComponentTests
{
    [Fact]
    public void Component_registers_only_sidewalk_settings()
    {
        var configuration = new ConfigurationBuilder().Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddCdaxModules(configuration, [new FunComponent()]);

        using var provider = services.BuildServiceProvider();

        Assert.NotNull(provider.GetRequiredService<SidewalkSettings>());
    }
}
