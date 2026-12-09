using Bazaar.Distribution;
using Bazaar.Server.ColumnSeal.Backfill;
using Bazaar.Server.ColumnSeal.Postgres;
using Bazaar.Server.Host.Composition;
using Bazaar.Server.Host.Startup;

namespace Bazaar.Server.Host.Tests;

/// <summary>
/// The host's <c>storage seal-backfill</c> finds the feature modules' backfill specs through the distribution manifest (role
/// <c>column-backfill</c>), so the host names no feature, and the command component is shipped.
/// </summary>
public sealed class SealBackfillCompositionTests
{
    [Fact]
    public void The_manifest_contributes_every_backfillable_table_and_the_command_component_is_listed()
    {
        var manifest = DistributionManifest.ReadEmbedded(typeof(HostComponents).Assembly, HostComponents.ManifestResource);
        var contributors = DistributionLoader.LoadRole<IColumnBackfillContributor>(manifest, SealBackfillSubcommand.ContributorRole).Select(m => m.Instance);

        var registry = new ColumnBackfillRegistry(contributors);

        Assert.Equal(
            ["approval", "broker_agent_grant", "broker_revocation", "broker_rotation_candidate", "community_action", "entry_ref", "owner_recovery_event", "ryusei_fire", "ryusei_trigger", "soul_versions", "task_events", "turn", "turn_step"],
            registry.Names);
        Assert.Single(HostComponents.All, c => c.Manifest.Id == SealBackfillComponent.ManifestDefinition.Id);
    }

    [Fact]
    public void Every_allowlisted_append_only_table_has_a_contributed_spec()
    {
        var manifest = DistributionManifest.ReadEmbedded(typeof(HostComponents).Assembly, HostComponents.ManifestResource);
        var registry = new ColumnBackfillRegistry(DistributionLoader.LoadRole<IColumnBackfillContributor>(manifest, SealBackfillSubcommand.ContributorRole).Select(m => m.Instance));

        foreach (var table in AppendOnlyBackfillAllowlist.All)
            Assert.NotNull(registry.Find(table.Table));
    }
}
