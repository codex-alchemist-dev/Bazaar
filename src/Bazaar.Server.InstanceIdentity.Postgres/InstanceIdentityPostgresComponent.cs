using Bazaar.Server.InstanceIdentity;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.InstanceIdentity.Postgres;

/// <summary>
/// The Postgres provider of the instance-identity module. It needs the shared <c>NpgsqlDataSource</c> in the container, supplied by the host.
/// The migration is the embedded <c>Sql/instance_identity</c> folder; the host's migration list reads it.
/// </summary>
public sealed class InstanceIdentityPostgresComponent : ICdaxModule
{
    /// <summary>The manifest, available without constructing the component.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "instance-identity-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        SoftDependsOn: ["instance-identity"],
        Provides: ["provider:instance-identity-postgres"],
        Description: "Postgres provider for the instance id: one UUIDv7 in privacy_settings, created once.",
        Tags: ["privacy", "identity", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddInstanceIdentityPostgres();
    }
}

/// <summary>Registration of the Postgres instance-id store, also used by the setup composition roots that do not load components.</summary>
public static class InstanceIdentityPostgresServiceCollectionExtensions
{
    /// <summary>Binds <see cref="IInstanceIdSource"/> and <see cref="IInstanceIdProvisioner"/> to one <see cref="PostgresInstanceId"/> (TryAdd). The caller registers <see cref="NpgsqlDataSource"/>.</summary>
    public static IServiceCollection AddInstanceIdentityPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(sp => new PostgresInstanceId(sp.GetRequiredService<NpgsqlDataSource>(), sp.GetService<TimeProvider>()));
        services.TryAddSingleton<IInstanceIdSource>(sp => sp.GetRequiredService<PostgresInstanceId>());
        services.TryAddSingleton<IInstanceIdProvisioner>(sp => sp.GetRequiredService<PostgresInstanceId>());
        return services;
    }
}
