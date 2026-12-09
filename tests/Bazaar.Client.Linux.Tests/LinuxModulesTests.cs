using Bazaar.Distribution;

namespace Bazaar.Client.Linux.Tests;

/// <summary>The Linux head's pane list is its distribution manifest, not C# (docs/design/BAZAAR-COMPONENTS.md, "Distribution manifests").</summary>
public sealed class LinuxModulesTests
{
    [Fact]
    public void Every_manifest_entry_loads_and_the_pane_ids_are_unique()
    {
        var modules = LinuxModules.Create();

        Assert.NotEmpty(modules);
        Assert.Equal(modules.Length, modules.Select(m => m.Id).Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void The_manifest_orders_the_pager_with_the_board_first_and_the_terminal_last()
    {
        var manifest = DistributionManifest.ReadEmbedded(typeof(LinuxModules).Assembly, LinuxModules.ManifestResource);
        var modules = LinuxModules.Create();

        Assert.Equal("Board", manifest.Entries[0].Member);
        // Service-role entries (no pane) are not part of the pager.
        Assert.Equal("Bazaar.Client.Calcinato.Panes.CalcinatoPanes", manifest.Entries.Last(static e => e.Role is null).Type);
        Assert.Equal(Contracts.Panes.PaneKinds.Kanban, modules[0].Id);
    }

    [Fact]
    public void The_company_system_panes_ship()
    {
        var ids = LinuxModules.Create().Select(m => m.Id).ToHashSet(StringComparer.Ordinal);

        Assert.Contains(Contracts.Panes.PaneKinds.Hive, ids);
        Assert.Contains(Contracts.Panes.PaneKinds.Health, ids);
    }

    [Fact]
    public void The_community_panes_ship()
    {
        var ids = LinuxModules.Create().Select(m => m.Id).ToHashSet(StringComparer.Ordinal);

        Assert.Contains(Contracts.Panes.PaneKinds.CommunityDrafts, ids);
        Assert.Contains(Contracts.Panes.PaneKinds.CommunityLog, ids);
    }

    [Fact]
    public void The_offline_sync_service_module_ships_in_the_service_role_and_stays_out_of_the_pane_list()
    {
        var manifest = DistributionManifest.ReadEmbedded(typeof(LinuxModules).Assembly, LinuxModules.ManifestResource);

        var services = DistributionLoader.LoadRole<Bazaar.Client.Abstractions.Services.IClientServiceModule>(manifest, "service");

        Assert.Equal("offline-sync", Assert.Single(services).Instance.Id);
        Assert.DoesNotContain(LinuxModules.Create(), m => m.GetType().Name.Contains("OfflineSync", StringComparison.Ordinal));
    }
}
