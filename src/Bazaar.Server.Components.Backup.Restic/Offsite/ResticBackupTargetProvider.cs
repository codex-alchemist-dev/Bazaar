using Bazaar.Server.Components.Backup.Processes;
using Cdax.Backup;

namespace Bazaar.Server.Components.Backup.Offsite;

/// <summary>
/// Provider for <c>restic_s3</c> and <c>restic_b2</c> (doc 33, "Provider modules [PROPOSED]"). One instance serves one kind. It
/// checks the policy, resolves the credentials reference and builds a <see cref="ResticBackupTarget"/> for the upload.
/// </summary>
public sealed class ResticBackupTargetProvider(OffsiteTargetKind kind, IProcessRunner runner) : IBackupTargetProvider
{
    public OffsiteTargetKind Kind { get; } = kind is OffsiteTargetKind.ResticS3 or OffsiteTargetKind.ResticB2
        ? kind
        : throw new ArgumentOutOfRangeException(nameof(kind), kind, "The restic provider serves restic_s3 and restic_b2 only.");

    public async Task<IBackupTarget> CreateAsync(BackupOffsiteSettings settings, IOffsiteCredentialSource credentials, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(credentials);
        if (settings.Target != Kind)
            throw new InvalidOperationException("The restic provider was asked for a different offsite target.");
        if (string.IsNullOrWhiteSpace(settings.Repository))
            throw new InvalidOperationException("backup.offsite_repository is empty.");
        if (string.IsNullOrWhiteSpace(settings.ResticPath))
            throw new InvalidOperationException("backup.offsite_restic_path is empty.");

        OffsiteRepositoryRules.ValidateRepository(Kind, settings.Repository);
        IReadOnlyDictionary<string, string> environment = string.IsNullOrWhiteSpace(settings.CredentialsRef)
            ? new Dictionary<string, string>()
            : OffsiteCredentialParser.Parse(await credentials.ReadAsync(settings.CredentialsRef, ct).ConfigureAwait(false));
        if (!string.IsNullOrWhiteSpace(settings.CredentialsRef))
            OffsiteRepositoryRules.ValidateCredentials(Kind, settings.Repository, environment);
        var name = Kind == OffsiteTargetKind.ResticS3 ? "restic-s3" : "restic-b2";
        return new ResticBackupTarget(runner, settings.ResticPath, settings.Repository, environment, name, settings.IncludeCookieProfiles);
    }
}
