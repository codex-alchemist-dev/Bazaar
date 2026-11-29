using Bazaar.Server.Providers.Linux;
using Bazaar.Server.Secrets;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Providers.Linux.Tests;

public sealed class ProvidersLinuxComponentTests
{
    [Fact]
    public void Registers_the_systemd_creds_resolver_only_on_linux()
    {
        var services = new ServiceCollection();
        new ProvidersLinuxComponent().AddServices(services, new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();

        var resolvers = provider.GetServices<IPlatformSecretResolver>().ToList();

        if (OperatingSystem.IsLinux())
        {
            var resolver = Assert.Single(resolvers);
            Assert.IsType<SystemdCredsSecretResolver>(resolver);
        }
        else
        {
            Assert.Empty(resolvers);
        }
    }
}
