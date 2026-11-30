using Bazaar.Client.Athanor.Pane;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Distribution;

namespace Bazaar.Client.Windows;

/// <summary>
/// The pane modules this head ships, in pager order. The list is data: the embedded <c>distribution.json</c> names each module's assembly
/// and type (docs/design/BAZAAR-COMPONENTS.md, "Distribution manifests"), so this head holds no C# list of panes. One list, shared by the
/// normal start and by <c>--self-check</c>.
/// </summary>
public static class WindowsModules
{
    /// <summary>The embedded resource name of this head's distribution manifest.</summary>
    public const string ManifestResource = "Bazaar.Client.Windows.distribution.json";

    /// <summary>The shipped pane modules, in the manifest's pager order.</summary>
    public static IPaneModule[] Create() => Create(new AthanorPaneModule());

    /// <summary>The same list with the given editor pane module, so the head can reach the instance that runs the editor commands.</summary>
    public static IPaneModule[] Create(AthanorPaneModule athanor)
    {
        ArgumentNullException.ThrowIfNull(athanor);

        var manifest = DistributionManifest.ReadEmbedded(typeof(WindowsModules).Assembly, ManifestResource);
        return [.. DistributionLoader.Load<IPaneModule>(manifest, [athanor]).Where(m => m.Applies).Select(m => m.Instance)];
    }
}
