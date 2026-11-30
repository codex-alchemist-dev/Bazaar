using Bazaar.Server.Modules.Health;
using Bazaar.Server.Security.Audit;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.ArchiveSync;

/// <summary>
/// The optional offsite option that mirrors backups to several children (docs/design/76-reimport-and-export-framework.md section 9). It
/// implements the existing <c>IBackupTarget</c> as a composite, so the backup component needs no change. The children are
/// <see cref="IArchiveSyncTarget"/> services the host or provider modules register. Binding the composite as the backup target needs a
/// composite kind in the backup component's target resolution, which is that component's owner's call (see the open questions).
/// </summary>
public sealed class ArchiveSyncComponent : ICdaxModule
{
    /// <summary>Migration namespace and history key for this component's SQL. Equals <see cref="ComponentManifest.MigrationNamespace"/>.</summary>
    public const string MigrationProvider = "archive_sync";

    /// <summary>The manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "archive-sync",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["backup", "audit"],
        Provides: ["feature:archive-sync"],
        SoftDependsOn: ["kodo", "notifications", "reimport"],
        EnabledByDefault: false,
        Description: "Optional offsite option: one composite backup target that fans out to several children with per-child cursors and drift detection.",
        Tags: ["backup", "optional"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(
            Manifest,
            ModuleProbe.Resolves<IArchiveTargetStore>(),
            ModuleProbe.Resolves<ISyncCursorStore>(),
            ModuleProbe.Resolves<IArchiveManifestStore>());
        services.AddSingleton<ISettingContribution, ArchiveSyncSettingContribution>();
        AddBazaarArchiveSync(services);
    }

    /// <summary>Registers the stores, planner inputs and the composite. Children are the registered <see cref="IArchiveSyncTarget"/> services.</summary>
    public static IServiceCollection AddBazaarArchiveSync(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IArchiveSyncSettings>(new DefaultArchiveSyncSettings());
        services.TryAddSingleton<IArchiveTargetStore>(_ => throw Unbound(nameof(IArchiveTargetStore)));
        services.TryAddSingleton<ISyncCursorStore>(_ => throw Unbound(nameof(ISyncCursorStore)));
        services.TryAddSingleton<IArchiveManifestStore>(_ => throw Unbound(nameof(IArchiveManifestStore)));
        services.TryAddSingleton<IArchiveSnapshotMap>(_ => throw Unbound(nameof(IArchiveSnapshotMap)));
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(sp => new CompositeBackupTarget(
            [.. sp.GetServices<IArchiveSyncTarget>()],
            sp.GetRequiredService<IArchiveTargetStore>(), sp.GetRequiredService<ISyncCursorStore>(), sp.GetRequiredService<IArchiveSnapshotMap>(),
            sp.GetRequiredService<IArchiveSyncSettings>(), sp.GetRequiredService<IAuditLog>(), sp.GetRequiredService<TimeProvider>()));
        return services;
    }

    private static InvalidOperationException Unbound(string port) => new(
        $"Archive sync port {port} has no production binding yet (docs/design/76-reimport-and-export-framework.md section 9.4). " +
        "Archive sync cannot run until a Postgres store over the archive_sync migration namespace is bound.");
}

/// <summary>Registration extensions for the module.</summary>
public static class ArchiveSyncServiceCollectionExtensions
{
    /// <inheritdoc cref="ArchiveSyncComponent.AddBazaarArchiveSync(IServiceCollection)" />
    public static IServiceCollection AddBazaarArchiveSync(this IServiceCollection services) => ArchiveSyncComponent.AddBazaarArchiveSync(services);
}
