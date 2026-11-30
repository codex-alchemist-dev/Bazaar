using Bazaar.Server.Components.Backup.Offsite;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Components.Backup.DirectoryTarget;

/// <summary>The directory offsite provider module (doc 33, "Provider modules [PROPOSED]"). Serves <c>backup.offsite_target = directory</c>.</summary>
public sealed class DirectoryBackupComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "backup-directory",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["backup"],
        Provides: ["backup-target:directory"],
        Description: "Offsite backup target that writes backups to a directory.",
        Tags: ["backup", "storage", "provider"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        services.AddSingleton<IBackupTargetProvider, DirectoryBackupTargetProvider>();
    }
}
