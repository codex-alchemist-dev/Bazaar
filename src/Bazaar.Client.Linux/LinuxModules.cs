using Bazaar.Client.Panes.Abstractions;
using Bazaar.Distribution;

namespace Bazaar.Client.Linux;

/// <summary>
/// The pane modules this head ships, in pager order (doc 30 section 1, mirroring the Windows head). The list is data: the embedded
/// <c>distribution.json</c> names each module's assembly and type (docs/design/BAZAAR-COMPONENTS.md, "Distribution manifests"). Only the
/// cross-platform Avalonia modules are in it. GitGui is composed without merge approval, which needs a device-bound signer (the merge card
/// says so).
/// </summary>
public static class LinuxModules
{
    /// <summary>The embedded resource name of this head's distribution manifest.</summary>
    public const string ManifestResource = "Bazaar.Client.Linux.distribution.json";

    /// <summary>The shipped pane modules, in the manifest's pager order.</summary>
    public static IPaneModule[] Create()
    {
        var manifest = DistributionManifest.ReadEmbedded(typeof(LinuxModules).Assembly, ManifestResource);
        return [.. DistributionLoader.Load<IPaneModule>(manifest).Where(m => m.Applies).Select(m => m.Instance)];
    }
}
