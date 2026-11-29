namespace Bazaar.Server.Components.Backup.Offsite;

/// <summary>The default policy when the host supplies none: no offsite target.</summary>
public sealed class NoOffsiteOptions : IBackupOffsiteOptions
{
    public Task<BackupOffsiteSettings> GetAsync(CancellationToken ct) => Task.FromResult(new BackupOffsiteSettings());
}
