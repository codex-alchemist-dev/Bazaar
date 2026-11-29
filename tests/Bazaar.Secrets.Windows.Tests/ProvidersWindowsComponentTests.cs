using Bazaar.Server.Providers.Windows;
using Bazaar.Server.Secrets;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Secrets.Windows.Tests;

public sealed class ProvidersWindowsComponentTests
{
    [Fact]
    public void Registers_the_dpapi_resolver_only_on_windows()
    {
        var services = new ServiceCollection();
        new ProvidersWindowsComponent().AddServices(services, new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();

        var resolvers = provider.GetServices<IPlatformSecretResolver>().ToList();

        if (OperatingSystem.IsWindows())
        {
            var resolver = Assert.Single(resolvers);
            Assert.IsType<DpapiSecretResolver>(resolver);
        }
        else
        {
            Assert.Empty(resolvers);
        }
    }
}
