using Bazaar.Server.DataVolume;
using Bazaar.Server.DataVolume.Linux;
using Bazaar.Server.DataVolume.Windows;

namespace Bazaar.Server.Host.Startup;

/// <summary>The data volume operators and providers of this OS, shared by <c>volume</c> and <c>storage</c>: one place per OS (doc 63 section 4).</summary>
internal static class VolumePlatform
{
    public static (List<IDataVolumeOperator> Operators, List<IDataVolumeProvider> Providers) Create()
    {
        // Each OS provider registers its own operator and provider behind its own platform guard; the host composes both and never branches on the OS.
        var services = new ServiceCollection();
        var configuration = new ConfigurationBuilder().Build();
        new LinuxDataVolumeComponent().AddServices(services, configuration);
        new WindowsDataVolumeComponent().AddServices(services, configuration);
        using var platform = services.BuildServiceProvider();

        var operators = platform.GetServices<IDataVolumeOperator>().ToList();
        var providers = new List<IDataVolumeProvider> { new DevPlainDataVolumeProvider() };
        providers.AddRange(platform.GetServices<IDataVolumeProvider>());
        return (operators, providers);
    }
}
