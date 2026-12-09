using Bazaar.Degradation;
using Bazaar.Server.Components.Backup.Jobs;
using Bazaar.Server.Components.Backup.Offsite;
using Bazaar.Server.Components.Backup.Processes;
using Bazaar.Server.Modules.Health;
using Cdax.Backup;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Jobs;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Components.Backup;

/// <summary>
/// Backup as a Bazaar Component (docs/design/33-backup-dr-and-export.md, docs/design/BAZAAR-COMPONENTS.md). Registers the run log that the
/// status card and alerts read. It depends on no other component. Base backups are opt-in and use the shared database connection
/// plus operator-supplied PostgreSQL binary and storage paths.
/// The run records are kept by the Postgres provider (<c>Bazaar.Server.Components.Backup.Postgres</c>, doc 33 "Durable run log").
/// </summary>
public sealed class BackupComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "backup",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:backup"],
        Description: "Backup feature. Keeps the run log that the status card and alerts read; it depends on no other component.",
        Tags: ["backup", "observability"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        // No database, no run history: the stand-in refuses to record and health names the missing database until the Postgres provider replaces it.
        services.TryAddSingleton<IBackupRunLog>(sp => new UnavailableBackupRunLog(
            DatabaseDegradation.Report(sp, ManifestDefinition.Id, "run-log", "Backup Postgres")));

        var options = new BaseBackupJobOptions();
        configuration.GetSection(BaseBackupJobOptions.SectionName).Bind(options);
        if (!options.Enabled)
            return;

        if (string.IsNullOrWhiteSpace(options.SetsRoot))
            throw new InvalidOperationException($"{BaseBackupJobOptions.SectionName}:SetsRoot is required when backups are enabled.");
        if (string.IsNullOrWhiteSpace(options.PgBinDirectory))
            throw new InvalidOperationException($"{BaseBackupJobOptions.SectionName}:PgBinDirectory is required when backups are enabled.");
        if (options.BaseSetsKept < 1)
            throw new InvalidOperationException($"{BaseBackupJobOptions.SectionName}:BaseSetsKept must be at least one.");

        services.AddSingleton(options);
        services.AddBackupProcessRunner(configuration);

        // Offsite (doc 33, "Offsite composition [PROPOSED]"). The target is chosen per upload from the live policy. Provider modules
        // (restic, directory) register IBackupTargetProvider; none and custom are handled here. The host replaces the two defaults
        // with settings and secret backed ones.
        services.TryAddSingleton<IBackupOffsiteOptions, NoOffsiteOptions>();
        services.TryAddSingleton<IOffsiteCredentialSource, UnavailableOffsiteCredentialSource>();
        services.TryAddSingleton<IBackupTargetResolver>(sp => new BackupTargetResolver(
            sp.GetRequiredService<IBackupOffsiteOptions>(),
            sp.GetRequiredService<IOffsiteCredentialSource>(),
            sp.GetServices<IBackupTargetProvider>(),
            sp,
            sp.GetRequiredService<TimeProvider>()));

        // The base-backup engine is a provider module (doc 33): the pg_basebackup module registers IBackupEngine when enabled.
        services.TryAddSingleton<BaseBackupJob>(sp => new BaseBackupJob(
            sp.GetRequiredService<IBackupEngine>(),
            options.SetsRoot,
            options.BaseSetsKept,
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<IBackupRunLog>(),
            sp.GetRequiredService<IProcessRunner>(),
            options.ArchiveDirectory,
            options.PgBinDirectory,
            sp.GetRequiredService<IBackupTargetResolver>(),
            options.OffsiteAttempts,
            options.OffsiteRetryDelay));
        services.AddSingleton<BaseBackupJobHandler>();
        services.AddSingleton<IJobHandler>(sp => sp.GetRequiredService<BaseBackupJobHandler>());
        services.AddSingleton(new RecurringJob(BaseBackupJobHandler.JobKind, options.Interval));
    }
}
