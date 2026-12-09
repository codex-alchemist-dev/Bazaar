using Cdax.Tabula;

namespace Bazaar.Server.SealedStorage.AuditAnchor;

/// <summary>
/// The audit operations of the sealed-storage anchor (doc 61 "Audit-log anchor"): class <see cref="AuditClass.System"/> (the host writing
/// about itself, never pruned) and <see cref="AuditOperation.RetentionExempt"/>, so a pruner built on the Tabula vocabulary keeps them even
/// if an operator ever sets a window for a class. The database guard (audit/0005) enforces the same rule for any pruner that ignores the
/// vocabulary.
/// </summary>
public sealed class SealAnchorAuditOperations : IAuditOperationSource
{
    /// <inheritdoc />
    public string ModuleId => SealedStorageAuditAnchorComponent.ManifestDefinition.Id;

    /// <inheritdoc />
    public IEnumerable<AuditOperation> Operations { get; } =
    [
        new(AuditLogSealAnchor.PublishKind, SealedStorageAuditAnchorComponent.ManifestDefinition.Id, AuditClass.System, ["scope", "generation", "manifestHash"],
            Privileged: false, RetentionExempt: true, OperationStatus.Active, PlannedUntilVersion: null, DocRef: "doc 61 Audit-log anchor"),
        new(AuditLogSealAnchor.ClearKind, SealedStorageAuditAnchorComponent.ManifestDefinition.Id, AuditClass.System, ["scope"],
            Privileged: false, RetentionExempt: true, OperationStatus.Active, PlannedUntilVersion: null, DocRef: "doc 61 Audit-log anchor"),
    ];
}
