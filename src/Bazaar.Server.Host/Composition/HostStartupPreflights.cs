using Bazaar.Server.DataVolume;
using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Modules.Startup;

namespace Bazaar.Server.Host.Composition;

/// <summary>
/// The early start checks the host runs through the generic <see cref="StartupPreflights"/> seam, before the service graph is built.
/// The host only lists them and supplies its OS KEK providers; each rule lives in its module.
/// </summary>
public static class HostStartupPreflights
{
    public static IReadOnlyList<IStartupPreflight> All { get; } =
    [
        new DataVolumePreflight(configuration => KekComponent.OpenExisting(configuration, HostKekProviders.All) as IDisposable),
    ];
}
