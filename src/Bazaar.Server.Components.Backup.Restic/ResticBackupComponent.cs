using Bazaar.Server.Components.Backup.Offsite;
using Bazaar.Server.Components.Backup.Processes;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Components.Backup.Restic;

/// <summary>
/// The restic offsite provider module (doc 33, "Provider modules [PROPOSED]"). Serves <c>restic_s3</c> and <c>restic_b2</c>.
/// It depends only on the backup component's abstractions, so the backup component never references restic.
/// </summary>
public sealed class ResticBackupComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "backup-restic",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["backup"],
        Provides: ["backup-target:restic-s3", "backup-target:restic-b2"],
        Description: "Offsite backup provider that sends encrypted restic backups to S3 or Backblaze B2 through the backup module.",
        Tags: ["backup", "provider", "storage"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        services.TryAddSingleton<IProcessRunner, SystemProcessRunner>();
        services.AddSingleton<IBackupTargetProvider>(sp => new ResticBackupTargetProvider(OffsiteTargetKind.ResticS3, sp.GetRequiredService<IProcessRunner>()));
        services.AddSingleton<IBackupTargetProvider>(sp => new ResticBackupTargetProvider(OffsiteTargetKind.ResticB2, sp.GetRequiredService<IProcessRunner>()));
    }
}
