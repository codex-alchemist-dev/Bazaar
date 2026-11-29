using Bazaar.Server.AgentSafety.Containment;
using Bazaar.Server.Host.Startup;
using Bazaar.Server.Vms.Environments;
using Bazaar.Server.Vms.Lifecycle;
using Bazaar.Server.Vms.Ports;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using ModuleAgentVmDirectory = Bazaar.Server.Vms.Abstractions.IAgentVmDirectory;

namespace Bazaar.Server.Host.Composition;

/// <summary>
/// The Vms module in the host: the environment repository and store, the operation locks and the read port. The backends are not
/// selected here. Each backend component registers itself, and <see cref="Bazaar.Server.Vms.Lifecycle.VmBackendComposition.AddBazaarVmBackendRouter"/>
/// builds the router after the components (see the host composition). The backfill of legacy rows reads the registrations when it starts.
/// </summary>
public static class VmsCompositionExtensions
{
    /// <summary>Registers the Vms module. Expects the shared <c>NpgsqlDataSource</c> to be registered already.</summary>
    public static IServiceCollection AddBazaarVms(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(sp => new EnvironmentRepository(sp.GetRequiredService<NpgsqlDataSource>()));
        services.TryAddSingleton<IEnvironmentVmStore>(sp => new EnvironmentVmStore(sp.GetRequiredService<EnvironmentRepository>()));
        services.TryAddSingleton<IAgentVmDirectory>(sp => new RepositoryAgentVmDirectory(sp.GetRequiredService<EnvironmentRepository>()));
        services.TryAddSingleton(new VmOperationLocks());
        // The read port for other modules (not the agent pauser's directory above): it reads records and calls no backend.
        services.TryAddSingleton<ModuleAgentVmDirectory>(sp => new EnvironmentAgentVmDirectory(sp.GetRequiredService<EnvironmentRepository>(), sp.GetService<IVmBackend>()));

        // Rows written before the router have no backend key. The old Host ran the first configured backend in the order Hyper-V, KVM,
        // Windows Sandbox, so that one takes the NULL rows once, at start. With no backend configured it logs and leaves them NULL.
        services.TryAddSingleton(sp => new VmBackendBackfill(sp.GetRequiredService<EnvironmentRepository>()));
        services.AddHostedService(sp => new VmBackendBackfillService(
            sp.GetRequiredService<VmBackendBackfill>(),
            VmBackendComposition.LegacyKeyFrom(sp),
            sp.GetRequiredService<ILogger<VmBackendBackfillService>>()));

        return services;
    }
}
