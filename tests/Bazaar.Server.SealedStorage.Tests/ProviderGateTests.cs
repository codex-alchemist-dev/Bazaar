using Bazaar.Server.SealedStorage.Linux;
using Bazaar.Server.SealedStorage.Windows;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.SealedStorage.Tests;

/// <summary>The file zeroer is registered by its OS provider component behind its own guard, not by a host OS check (doc 03, doc 61).</summary>
public sealed class ProviderGateTests
{
    [Fact]
    public void Only_the_provider_for_this_OS_registers_a_zeroer()
    {
        var services = new ServiceCollection();
        var configuration = new ConfigurationBuilder().Build();

        try
        {
            new SealedStorageLinuxComponent().AddServices(services, configuration);
            new SealedStorageWindowsComponent().AddServices(services, configuration);
        }
        finally
        {
            // The providers also set the process-wide zeroer; other tests in this assembly expect the fail-safe default.
            SecureFileZeroerRegistry.Reset();
        }

        var expected = OperatingSystem.IsLinux() || OperatingSystem.IsWindows() ? 1 : 0;
        Assert.Equal(expected, services.Count(d => d.ServiceType == typeof(ISecureFileZeroer)));
    }
}
