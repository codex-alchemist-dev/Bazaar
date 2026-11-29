using Cdax.Backup;

namespace Bazaar.Server.Components.Backup.Offsite;

/// <summary>Provider for <c>backup.offsite_target = directory</c> (doc 33, "Provider modules [PROPOSED]").</summary>
public sealed class DirectoryBackupTargetProvider(TimeProvider time) : IBackupTargetProvider
{
    public OffsiteTargetKind Kind => OffsiteTargetKind.Directory;

    public Task<IBackupTarget> CreateAsync(BackupOffsiteSettings settings, IOffsiteCredentialSource credentials, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (string.IsNullOrWhiteSpace(settings.DirectoryRoot))
            throw new InvalidOperationException("backup.offsite_directory is empty.");
        IBackupTarget target = new DirectoryBackupTarget(settings.DirectoryRoot, settings.IncludeCookieProfiles, time);
        return Task.FromResult(target);
    }
}
