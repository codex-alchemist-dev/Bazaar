using Bazaar.Server.Alerts;
using Bazaar.Server.Components.Backup.Recovery;

namespace Bazaar.Server.OwnerRecovery;

/// <summary>
/// Publishes the owner-recovery alert through the Alerts module (doc 96; doc 48 section 7: "alerts repeat at intervals during the lock").
/// One alert per case, top tier, owner role; the Alerts reminder policy of that tier does the repeating, and the alert stays open until
/// the case ends. Identifiers only: no key material, no share, no passphrase. A failed publish throws, so recovery never starts silently.
/// </summary>
public sealed class AlertsRecoveryAlertSink(IAlertPublisher publisher) : IRecoveryAlertSink
{
    /// <inheritdoc />
    public async Task SendAsync(IReadOnlyList<RecoveryAlert> alerts, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(alerts);
        foreach (var byCase in alerts.GroupBy(a => a.CaseId, StringComparer.Ordinal))
        {
            var devices = byCase.Where(a => a.Target == RecoveryAlertTarget.OwnerDevice).Select(a => a.RecipientId).Order(StringComparer.Ordinal).ToArray();
            var backups = byCase.Where(a => a.Target == RecoveryAlertTarget.BackupOwner).Select(a => a.RecipientId).Order(StringComparer.Ordinal).ToArray();
            var earliest = byCase.Min(a => a.EarliestCompletion);
            var publication = new AlertPublication(
                Producer: OwnerRecoveryCoordinator.AlertProducer,
                Kind: OwnerRecoveryCoordinator.AlertKind,
                Fingerprint: OwnerRecoveryCoordinator.Fingerprint(byCase.Key),
                TierKey: OwnerRecoveryCoordinator.AlertTier,
                SubjectRef: "recovery-case:" + byCase.Key,
                PayloadIds: new Dictionary<string, string>
                {
                    ["caseId"] = byCase.Key,
                    ["earliestCompletion"] = OwnerRecoveryCoordinator.Iso(earliest),
                    ["ownerDevices"] = string.Join(',', devices),
                    ["backupOwners"] = string.Join(',', backups),
                },
                SourceTrust: AlertSourceTrust.Clean,
                OwningRole: "owner");
            var result = await publisher.PublishAsync(publication, ct).ConfigureAwait(false);
            if (result is null)
            {
                throw new InvalidOperationException("The Alerts module did not accept the owner-recovery alert; recovery must not start unannounced.");
            }
        }
    }
}
