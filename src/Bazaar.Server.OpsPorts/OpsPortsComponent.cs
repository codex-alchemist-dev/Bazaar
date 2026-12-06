using Bazaar.Client.Tui.Dashboard;
using Bazaar.Roles.Abstractions;
using Bazaar.Server.Alerts;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.WebAdmin;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.OpsPorts;

/// <summary>
/// The real ports the resident TUI reads (docs/design/58-server-tui.md section 3 and 5, doc 51 audit view). It registers defaults
/// only, with <c>TryAdd</c>, so an owning module's own implementation of a port wins. It needs <see cref="IRoleStore"/> and
/// <see cref="IPermissionChecker"/> (the roles module) for the gate and the roles check. The audit view's Postgres reader is not here: the
/// Postgres provider module (<c>Bazaar.Server.OpsPorts.Postgres</c>, <c>AddOpsPortsPostgres</c>) registers it, so this feature project
/// holds no Npgsql. A port whose dependency is missing is not registered, and its screen shows "unavailable".
/// <para>The TUI is a separate process from the server, so the status and Kodo ports read the files the server writes
/// (<c>AdminStatusFile</c> from the host, <c>KodoSnapshotFile</c> from the Kodo module); the owning modules implement the same ports
/// in-process for the web panel. The identity ports (<c>IAdminUserDirectory</c>, <c>IAdminDeviceDirectory</c>, <c>IOpsDeviceRevoker</c>)
/// are implemented by <c>Bazaar.Server.Remote</c> and <c>IAdminApprovalSource</c> by <c>Bazaar.Server.Security</c>; the TUI host and the
/// server host register them (doc 58 section 4a). Not here: <c>IAdminModuleSelection</c>, whose owning module has no read model yet.</para>
/// </summary>
public sealed class OpsPortsComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "ops-ports",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["roles", "audit"],
        SoftDependsOn: ["alerts"],
        Provides: ["feature:ops-ports"],
        Description: "Registers default ports that let the server TUI read status, audit, roles and device screens without copies of its own.",
        Tags: ["infrastructure", "observability"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        var options = OpsPortsOptions.FromConfiguration(configuration);
        services.TryAddSingleton(options);
        services.TryAddSingleton<IOpsLogSource>(new FileOpsLogSource(options.LogFile, options.MaxReadBytes));
        services.TryAddSingleton<IOpsEventSource>(new FileOpsEventSource(options.EventFile, options.MaxReadBytes));
        services.TryAddSingleton<IOpsCrashJournal>(new FileOpsCrashJournal(options.CrashJournalFile, options.MaxReadBytes));
        services.TryAddSingleton(new OpsLogFileWriter(options.LogFile));
        services.TryAddSingleton(new OpsEventFileWriter(options.EventFile));
        services.TryAddSingleton<IOpsAuthorizer>(sp => new RolesOpsAuthorizer(sp.GetRequiredService<IPermissionChecker>()));
        services.TryAddSingleton<IAdminStatusSource>(sp => new FileAdminStatusSource(options.StatusFile, sp.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton<IAdminKodoSource>(sp => new FileAdminKodoSource(options.KodoSnapshotFile, sp.GetRequiredService<TimeProvider>()));

        // Open alerts (doc 96): only when the Alert module's store is composed in this process. Without it the port is absent and the
        // TUI shows no alerts section and no error.
        services.TryAddSingleton<IOpsAlertSource>(sp => sp.GetService<IAlertStore>() is { } store
            ? new StoreOpsAlertSource(store, sp.GetService<AlertTierRegistry>() ?? AlertTierRegistry.Default)
            : NoOpsAlertSource.Instance);

        // The gate says "on the box" only because the host got here: it holds the operator's database reference (see the class remarks
        // of RoleStoreOwnerLocalGate). A host that cannot prove that passes false by registering its own IOwnerLocalGate first.
        services.TryAddSingleton<RoleStoreOwnerLocalGate>(sp =>
            new RoleStoreOwnerLocalGate(sp.GetRequiredService<IRoleStore>(), () => true, sp.GetRequiredService<OpsPortsOptions>().OwnerPrincipalId));
        services.TryAddSingleton<IOwnerLocalGate>(sp => sp.GetRequiredService<RoleStoreOwnerLocalGate>());
    }
}
