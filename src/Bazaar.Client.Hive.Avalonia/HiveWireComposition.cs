using Bazaar.Client.Abstractions.Wire;
using Bazaar.Client.Hive.Grants;
using Bazaar.Client.Panes.Abstractions;

namespace Bazaar.Client.Hive;

/// <summary>Composition of the Hive grant actions for a head (doc 25, Hive grant wire request).</summary>
public static class HiveWireComposition
{
    /// <summary>
    /// Adds the grant actions the Hive pane uses, sent through <paramref name="requests"/> (a head's shared wire socket). A head that
    /// does not call this leaves the pane's grant buttons disabled.
    /// </summary>
    public static PaneModuleContext WithHiveGrants(this PaneModuleContext context, IWireRequester requests)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(requests);

        return context.With<IHiveGrantActions>(new WireHiveGrantActions(requests));
    }
}
