using Bazaar.Install.Abstractions;
using Bazaar.Server.Modules.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Modules.Postgres;

public static class ModuleManagerPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers the module manager's Postgres store as <see cref="IModuleInstallStore"/> (<see cref="ModuleManagerRepository"/>).
    /// The host calls this after the shared <c>NpgsqlDataSource</c> and the audit log are registered. Only <c>TryAdd</c>, so a host
    /// that already supplies a store keeps its own.
    /// </summary>
    public static IServiceCollection AddBazaarModuleManagerPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<IModuleInstallStore, ModuleManagerRepository>();
        return services;
    }
}
