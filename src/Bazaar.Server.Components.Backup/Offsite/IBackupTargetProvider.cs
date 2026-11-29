using Cdax.Backup;

namespace Bazaar.Server.Components.Backup.Offsite;

/// <summary>
/// An offsite-store provider module (doc 33, "Provider modules [PROPOSED]"). One provider serves one
/// <c>backup.offsite_target</c> kind, for example restic to S3 or a local directory. The backup component picks the provider
/// whose <see cref="Kind"/> matches the current policy, so a provider that is not installed leaves its kind unavailable.
/// </summary>
public interface IBackupTargetProvider
{
    /// <summary>The setting value this provider serves.</summary>
    OffsiteTargetKind Kind { get; }

    /// <summary>Builds the target for one upload from the policy reading. Throws when the policy is incomplete.</summary>
    Task<IBackupTarget> CreateAsync(BackupOffsiteSettings settings, IOffsiteCredentialSource credentials, CancellationToken ct);
}
