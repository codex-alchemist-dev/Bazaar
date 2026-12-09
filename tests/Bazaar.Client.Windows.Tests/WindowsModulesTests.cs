using Bazaar.Client.Athanor.Pane;
using Bazaar.Distribution;

namespace Bazaar.Client.Windows.Tests;

/// <summary>The Windows head's pane list is its distribution manifest, not C# (docs/design/BAZAAR-COMPONENTS.md, "Distribution manifests").</summary>
public sealed class WindowsModulesTests
{
    [Fact]
    public void Every_manifest_entry_loads_and_the_pane_ids_are_unique()
    {
        var modules = WindowsModules.Create();

        Assert.NotEmpty(modules);
        Assert.Equal(modules.Length, modules.Select(m => m.Id).Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void The_head_keeps_the_athanor_module_it_hands_in()
    {
        var athanor = new AthanorPaneModule();

        var modules = WindowsModules.Create(athanor);

        Assert.Contains(athanor, modules);
    }

    [Fact]
    public void The_manifest_lists_the_community_panes_that_only_this_head_composes()
    {
        var manifest = DistributionManifest.ReadEmbedded(typeof(WindowsModules).Assembly, WindowsModules.ManifestResource);

        Assert.Contains(manifest.Entries, e => e.Type == "Bazaar.Client.Windows.CommunityPanes");
        Assert.Contains(manifest.Entries, e => e.Type == "Bazaar.Client.Athanor.Pane.AthanorPaneModule");
    }

    [Fact]
    public void The_offline_sync_service_module_ships_in_the_service_role_and_stays_out_of_the_pane_list()
    {
        var manifest = DistributionManifest.ReadEmbedded(typeof(WindowsModules).Assembly, WindowsModules.ManifestResource);

        var services = DistributionLoader.LoadRole<Bazaar.Client.Abstractions.Services.IClientServiceModule>(manifest, "service");

        Assert.Equal("offline-sync", Assert.Single(services).Instance.Id);
        Assert.DoesNotContain(WindowsModules.Create(), m => m.GetType().Name.Contains("OfflineSync", StringComparison.Ordinal));
    }
}
