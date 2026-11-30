using Bazaar.Server.Components.Backup.Engines;
using Bazaar.Server.Components.Backup.Jobs;
using Bazaar.Server.Components.Backup.Processes;
using Bazaar.Server.Modules.Health;
using Cdax.Backup;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.Components.Backup.PgBasebackup;

/// <summary>
/// The <c>pg_basebackup</c> engine module (doc 33, "Provider modules [PROPOSED]"). It is the only backup module that reads the
/// Postgres connection string. It registers nothing unless base backups are enabled, as before the split.
/// </summary>
public sealed class PgBasebackupComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "backup-pg-basebackup",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["backup"],
        Provides: ["backup-engine:pg_basebackup"],
        Description: "Base backup engine that runs pg_basebackup. It is off unless base backups are enabled.",
        Tags: ["backup", "data", "provider"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        var options = new BaseBackupJobOptions();
        configuration.GetSection(BaseBackupJobOptions.SectionName).Bind(options);
        if (!options.Enabled)
            return;

        services.TryAddSingleton<IProcessRunner, SystemProcessRunner>();
        services.TryAddSingleton<IBackupEngine>(sp => new PgBasebackupEngine(
            sp.GetRequiredService<IProcessRunner>(),
            options.PgBinDirectory,
            sp.GetRequiredService<NpgsqlDataSource>().ConnectionString,
            sp.GetRequiredService<TimeProvider>()));
    }
}
