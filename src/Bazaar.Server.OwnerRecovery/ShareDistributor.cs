using Bazaar.Server.Components.Backup.Recovery;

namespace Bazaar.Server.OwnerRecovery;

/// <summary>
/// The share-splitting step of setup (doc 48 section 7a, PROPOSED), apart from the coordinator so a caller that only distributes shares
/// (the owner setup route) needs no alert sink or enrolment. Holds nothing.
/// </summary>
public static class ShareDistributor
{
    /// <summary>
    /// Splits <paramref name="secret"/> with the policy's k and n, seals one envelope per backup owner under that owner's passphrase and
    /// hands each to <paramref name="delivery"/>, in ordinal order of owner id. Returns the key check.
    /// </summary>
    /// <exception cref="ArgumentException">The number of backup owners differs from the policy's n.</exception>
    public static async Task<byte[]> DistributeAsync(
        IShareDeliverySink delivery,
        ReadOnlyMemory<byte> secret,
        QuorumPolicy policy,
        IReadOnlyDictionary<string, string> backupOwnerPassphrases,
        KdfOptions kdf,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(delivery);
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(backupOwnerPassphrases);
        if (backupOwnerPassphrases.Count != policy.BackupOwnerCount)
        {
            throw new ArgumentException($"The policy has {policy.BackupOwnerCount} backup owners; got {backupOwnerPassphrases.Count}.", nameof(backupOwnerPassphrases));
        }

        var set = ShamirSecretSharing.Split(secret.Span, policy.Threshold, policy.BackupOwnerCount);
        var i = 0;
        foreach (var (ownerId, passphrase) in backupOwnerPassphrases.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            var envelope = ShareEnvelope.Seal(set.Shares[i++], policy.Threshold, set.KeyCheck, ownerId, passphrase, kdf);
            await delivery.DeliverAsync(ownerId, envelope, ct).ConfigureAwait(false);
        }

        return set.KeyCheck;
    }
}
