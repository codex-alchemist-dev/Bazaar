using Cdax.Tabula;

namespace Bazaar.Server.SealedStorage.AuditAnchor.Tests;

/// <summary>The anchor's audit operations are retention exempt in the Tabula vocabulary (doc 61 "Audit-log anchor"; the database guard is audit/0005).</summary>
public sealed class SealAnchorRetentionTests
{
    [Fact]
    public void Both_anchor_kinds_are_registered_system_class_and_retention_exempt()
    {
        var registry = new AuditOperationRegistry([new SealAnchorAuditOperations()]);

        foreach (var kind in new[] { AuditLogSealAnchor.PublishKind, AuditLogSealAnchor.ClearKind })
        {
            Assert.True(registry.TryGet(kind, out var operation), kind);
            Assert.True(operation.RetentionExempt, kind);
            Assert.Equal(AuditClass.System, operation.Class);
            Assert.Equal(OperationStatus.Active, operation.Status);
        }
    }

    [Fact]
    public void Every_kind_the_anchor_writes_has_an_exempt_operation_and_matches_the_database_guard_prefix()
    {
        var kinds = new SealAnchorAuditOperations().Operations.Select(o => o.Kind).ToList();

        Assert.Equal([AuditLogSealAnchor.PublishKind, AuditLogSealAnchor.ClearKind], kinds);
        Assert.All(kinds, k => Assert.StartsWith("seal.anchor.", k, StringComparison.Ordinal)); // audit/0005 guards left(kind, 12) = 'seal.anchor.'
        Assert.All(new SealAnchorAuditOperations().Operations, o => Assert.True(o.RetentionExempt));
    }

    [Fact]
    public void The_system_class_has_no_retention_window_so_the_tabula_policy_never_prunes_anchor_rows()
    {
        var now = new DateTimeOffset(2026, 12, 9, 0, 0, 0, TimeSpan.Zero);

        Assert.Null(new AuditRetentionPolicy([]).Horizon(AuditClass.System, now));
        Assert.Throws<ArgumentException>(() => new AuditRetentionPolicy([new AuditRetentionRule(AuditClass.System, RetentionMode.Fixed, 30)]));
    }
}
