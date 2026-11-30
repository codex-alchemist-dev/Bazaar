namespace Bazaar.Server.Components.Backup.Offsite;

/// <summary>
/// Reads <c>backup.target</c> (doc 33, settings table and "Offsite composition [PROPOSED]") into the offsite policy. The scheme
/// picks the kind (<c>s3</c> to restic S3, <c>b2</c> to restic B2, <c>file</c> to directory, <c>custom</c> to custom). The location
/// fills the matching key only when that key is empty, so an explicit <c>backup.offsite_*</c> value always wins. For restic the
/// location is the whole restic repository string (doc 33 gives <c>s3:https://...</c> and <c>b2:bucket:path</c>), so the
/// repository is the full <c>backup.target</c> value.
/// </summary>
public static class BackupTargetLocation
{
    /// <summary>Returns the policy with <c>backup.target</c> applied. An empty <c>backup.target</c> returns the policy unchanged.</summary>
    /// <exception cref="InvalidOperationException">The target is not <c>scheme:location</c>, or its scheme conflicts with an explicit <c>backup.offsite_target</c>.</exception>
    public static BackupOffsiteSettings Apply(BackupOffsiteSettings settings)
    {
        // backup.target is empty, so backup.offsite_target stays the source. That key is kept for one release as the fallback.
        if (string.IsNullOrWhiteSpace(settings.BackupTarget))
        {
            return settings;
        }

        var colon = settings.BackupTarget.IndexOf(':');
        if (colon <= 0 || colon == settings.BackupTarget.Length - 1)
        {
            throw new InvalidOperationException("backup.target must be scheme:location.");
        }

        var scheme = settings.BackupTarget[..colon];
        var location = settings.BackupTarget[(colon + 1)..];
        switch (scheme)
        {
            case "s3":
                return Restic(settings, OffsiteTargetKind.ResticS3, settings.BackupTarget);

            case "b2":
                return Restic(settings, OffsiteTargetKind.ResticB2, settings.BackupTarget);

            case "file":
                Require(settings, OffsiteTargetKind.Directory);
                return settings with
                {
                    Target = OffsiteTargetKind.Directory,
                    DirectoryRoot = string.IsNullOrEmpty(settings.DirectoryRoot) ? location : settings.DirectoryRoot,
                };

            case "custom":
                Require(settings, OffsiteTargetKind.Custom);
                return settings with { Target = OffsiteTargetKind.Custom };

            default:
                throw new InvalidOperationException($"backup.target scheme '{scheme}' is not one of file, s3, b2 or custom.");
        }
    }

    private static BackupOffsiteSettings Restic(BackupOffsiteSettings settings, OffsiteTargetKind kind, string repository)
    {
        Require(settings, kind);
        return settings with
        {
            Target = kind,
            Repository = string.IsNullOrEmpty(settings.Repository) ? repository : settings.Repository,
        };
    }

    // An explicit backup.offsite_target is kept. A different kind is a conflict, and the upload fails closed rather than guess.
    private static void Require(BackupOffsiteSettings settings, OffsiteTargetKind kind)
    {
        if (settings.Target is not OffsiteTargetKind.None && settings.Target != kind)
        {
            throw new InvalidOperationException($"backup.target scheme does not match backup.offsite_target {settings.Target}.");
        }
    }
}
