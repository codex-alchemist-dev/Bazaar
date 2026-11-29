using Bazaar.Server.SealedGit;
using Bazaar.Server.SealedGit.Linux;
using Bazaar.Server.SealedGit.Windows;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.SealedVault.Tests;

/// <summary>Resolves the provider of the OS the tests run on, the way the Host composes it.</summary>
internal static class TestPlatform
{
    internal static ISealedGitPlatform Create()
    {
        var services = new ServiceCollection();
        var config = new ConfigurationBuilder().Build();
        new LinuxSealedGitComponent().AddServices(services, config);
        new WindowsSealedGitComponent().AddServices(services, config);
        return services.BuildServiceProvider().GetRequiredService<ISealedGitPlatform>();
    }
}
