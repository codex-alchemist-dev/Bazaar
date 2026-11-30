using System.Text.Json;
using Cdax.Core;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.ArchiveSync.Tests;

/// <summary>The module's manifest, settings and SQL (doc 76 sections 9.2, 9.4, 9.5).</summary>
public sealed class ArchiveSyncComponentTests
{
    private static readonly SettingActor _operator = new(Cdax.Core.Principal.System("setup.plan"), SettingRole.Operator);
    private static readonly SettingRegistry _registry = SettingRegistry.Combine([], [new ArchiveSyncSettingContribution()]);

    private static SettingEvaluation Eval(string name, string json)
    {
        Assert.True(_registry.TryGet(name, out var definition));
        using var doc = JsonDocument.Parse(json);
        return definition!.Evaluate(_operator, doc.RootElement);
    }

    [Fact]
    public void The_manifest_is_the_documented_optional_feature()
    {
        var m = ArchiveSyncComponent.ManifestDefinition;
        Assert.Equal("archive-sync", m.Id);
        Assert.Equal(ComponentKind.Feature, m.Kind);
        Assert.False(m.EnabledByDefault);
        Assert.Equal(["backup", "audit"], m.DependsOn);
        Assert.Contains("kodo", m.Soft);
        Assert.Contains("notifications", m.Soft);
        Assert.Equal("archive_sync", m.MigrationNamespace);
        Assert.False(string.IsNullOrWhiteSpace(m.Description));
        Assert.NotEmpty(m.TagList);
    }

    [Fact]
    public void The_sql_ships_embedded_in_the_component_namespace_with_the_four_documented_tables()
    {
        var resource = Assert.Single(typeof(ArchiveSyncComponent).Assembly.GetManifestResourceNames(), n => n.EndsWith("0001_cursor.sql", StringComparison.Ordinal));
        Assert.Contains("archive_sync", resource, StringComparison.Ordinal);
        using var reader = new StreamReader(typeof(ArchiveSyncComponent).Assembly.GetManifestResourceStream(resource)!);
        var sql = reader.ReadToEnd();
        foreach (var table in new[] { "archive_sync_target", "archive_sync_cursor", "archive_sync_manifest", "archive_sync_snapshot" })
        {
            Assert.Contains("CREATE TABLE " + table, sql, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void The_contribution_registers_exactly_the_documented_keys_with_safe_defaults()
    {
        Assert.Equal(
            ["archive_sync.drift_policy", "archive_sync.enabled", "archive_sync.max_parallel_targets", "archive_sync.min_targets_ok", "archive_sync.mirror_deletions", "archive_sync.pause_on_unreachable"],
            new ArchiveSyncSettingContribution().Settings.Select(d => d.Name).Order(StringComparer.Ordinal));
        var d = new DefaultArchiveSyncSettings();
        Assert.Equal((1, 4, false, DriftPolicy.Flag), (d.MinTargetsOk, d.MaxParallelTargets, d.MirrorDeletions, d.DriftPolicy));
        Assert.False(ArchiveSyncSettings.Enabled.Default);
    }

    [Theory]
    [InlineData("archive_sync.enabled")]
    [InlineData("archive_sync.mirror_deletions")]
    public void Data_leaving_the_install_and_mirrored_deletions_need_owner_approval(string key)
    {
        Assert.Equal(SettingWriteOutcome.PendingApproval, Eval(key, "true").Outcome);
        Assert.Equal(SettingWriteOutcome.Accepted, Eval(key, "false").Outcome);
    }

    [Fact]
    public void Pause_on_unreachable_cannot_be_disabled()
    {
        Assert.NotEqual(SettingWriteOutcome.Accepted, Eval("archive_sync.pause_on_unreachable", "false").Outcome);
        Assert.Equal(SettingWriteOutcome.Accepted, Eval("archive_sync.pause_on_unreachable", "true").Outcome);
    }

    [Theory]
    [InlineData("archive_sync.min_targets_ok", "0")]
    [InlineData("archive_sync.max_parallel_targets", "0")]
    public void Floors_are_enforced(string key, string json)
    {
        Assert.NotEqual(SettingWriteOutcome.Accepted, Eval(key, json).Outcome);
    }

    [Fact]
    public async Task The_component_registers_its_stores_and_resolves_the_composite()
    {
        var services = new ServiceCollection();
        services.AddSingleton<Bazaar.Server.Security.Audit.IAuditLog, RecordingAuditLog>();
        services.AddSingleton<IArchiveSyncTarget>(new FakeChild("a"));
        services.AddSingleton<IArchiveTargetStore, InMemoryArchiveTargetStore>();
        services.AddSingleton<ISyncCursorStore, InMemorySyncCursorStore>();
        services.AddSingleton<IArchiveManifestStore, InMemoryArchiveManifestStore>();
        services.AddSingleton<IArchiveSnapshotMap, InMemoryArchiveSnapshotMap>();
        new ArchiveSyncComponent().AddServices(services, new ConfigurationBuilder().Build());
        await using var sp = services.BuildServiceProvider();
        var composite = sp.GetRequiredService<CompositeBackupTarget>();
        var snap = await composite.PutDirectoryAsync("/tmp/x", [], TestContext.Current.CancellationToken);
        Assert.StartsWith("arc-", snap.SnapshotId, StringComparison.Ordinal);
    }
}

public sealed class ArchiveSyncUnboundTests
{
    [Fact]
    public void Without_bound_stores_the_composite_fails_at_resolve_time_rather_than_using_memory()
    {
        var services = new ServiceCollection();
        services.AddSingleton<Bazaar.Server.Security.Audit.IAuditLog, RecordingAuditLog>();
        new ArchiveSyncComponent().AddServices(services, new ConfigurationBuilder().Build());
        using var sp = services.BuildServiceProvider();
        Assert.Throws<InvalidOperationException>(() => sp.GetRequiredService<CompositeBackupTarget>());
    }
}
