using System.Globalization;
using Bazaar.Server.Alerts;
using Bazaar.Server.Components.Backup.Recovery;
using Bazaar.Server.DeviceEnrolment;

namespace Bazaar.Server.OwnerRecovery;

/// <summary>
/// Glue between the pure recovery state machine and the rest of the instance (doc 48 sections 7 and 7a): hands out shares, raises and
/// resolves the recovery alert through the Alerts module, and, after a completed recovery, revokes the old keys and issues the one-time
/// code the existing enrolment ceremony (doc 32 section 5b) uses for the new owner device. It persists nothing and holds no secrets.
/// </summary>
public sealed class OwnerRecoveryCoordinator(
    IShareDeliverySink delivery,
    IRecoveryAlertSink alerts,
    IDeviceEnrolment enrolment,
    IOwnerDeviceRevoker? revoker = null,
    IAlertPublisher? alertPublisher = null)
{
    /// <summary>Alert kind published for an owner recovery (doc 96 producer token).</summary>
    public const string AlertKind = "backup.owner-recovery";

    /// <summary>The alert producer id.</summary>
    public const string AlertProducer = "owner-recovery";

    /// <summary>Alert tier: the top one, so reminders repeat per the operator's red-tier policy during the lock.</summary>
    public const string AlertTier = "red";

    /// <summary>
    /// Splits <paramref name="secret"/> with the policy's k and n, seals one envelope per backup owner under that owner's passphrase
    /// and delivers it. Returns the key check, which the caller stores with the bundle header; shares and secret are not kept.
    /// </summary>
    /// <exception cref="ArgumentException">The number of backup owners differs from the policy's n.</exception>
    public Task<byte[]> DistributeSharesAsync(
        ReadOnlyMemory<byte> secret,
        QuorumPolicy policy,
        IReadOnlyDictionary<string, string> backupOwnerPassphrases,
        KdfOptions kdf,
        CancellationToken ct = default) =>
        ShareDistributor.DistributeAsync(delivery, secret, policy, backupOwnerPassphrases, kdf, ct);

    /// <summary>Sends a transition's alerts and resolves the recovery alert when the case ends. Call after the events are audited.</summary>
    public async Task ApplyAsync(RecoveryTransition transition, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(transition);
        if (transition.Alerts.Count > 0)
        {
            await alerts.SendAsync(transition.Alerts, ct).ConfigureAwait(false);
        }

        if (transition.Case.State is RecoveryState.Completed or RecoveryState.Cancelled && alertPublisher is not null)
        {
            await alertPublisher.ResolveAsync(Fingerprint(transition.Case.CaseId), AlertProducer, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// After a completed recovery: revokes the owner's old devices, then issues a one-time console code through the existing ceremony.
    /// The new device still enrols through <c>IDeviceEnrolment.CompleteAsync</c> with a <c>ConsoleCodeStarter</c>, which checks attestation
    /// and the biometric credential. Fails closed when the case is not Completed or no revoker is registered.
    /// </summary>
    public async Task<RecoveryEnrolmentResult> EnrolNewOwnerDeviceAsync(RecoveryCase completed, Guid ownerHumanId, DateTimeOffset now, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(completed);
        if (completed.State != RecoveryState.Completed)
        {
            return new RecoveryEnrolmentResult(RecoveryEnrolmentStatus.CaseNotCompleted);
        }

        if (revoker is null)
        {
            return new RecoveryEnrolmentResult(RecoveryEnrolmentStatus.RevokerMissing);
        }

        int revoked;
        try
        {
            revoked = await revoker.RevokeAllAsync(ownerHumanId, "owner-recovery:" + completed.CaseId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new RecoveryEnrolmentResult(RecoveryEnrolmentStatus.RevokeFailed);
        }

        var code = await enrolment.IssueConsoleCodeAsync(ownerHumanId, now, ct).ConfigureAwait(false);
        return new RecoveryEnrolmentResult(RecoveryEnrolmentStatus.Issued, code, revoked);
    }

    internal static string Fingerprint(string caseId) => "backup.owner-recovery:" + caseId;

    internal static string Iso(DateTimeOffset at) => at.ToString("O", CultureInfo.InvariantCulture);
}
