using Bazaar.Server.Modules.Health;
using Bazaar.Server.Support.Abstractions;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.Support.Postgres;

/// <summary>
/// The Postgres provider for the support module (docs/design/77-status-incidents-and-support.md section 16): the ticket store over the
/// tables the base module migrates (namespace <c>support</c>). It ships no SQL of its own.
/// </summary>
public sealed class SupportPostgresComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "support-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["support"],
        Provides: ["support:store:postgres"],
        EnabledByDefault: false,
        Description: "Postgres provider for the support module: tickets, messages, links and the event log.",
        Tags: ["support", "data", "provider"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(
            Manifest,
            ModuleProbe.Resolves<NpgsqlDataSource>("data-source"),
            ModuleProbe.Resolves<ITicketStore>("ticket-store"));
        services.AddBazaarSupportPostgres();
    }
}

/// <summary>Registers the Postgres ticket store.</summary>
public static class SupportPostgresRegistration
{
    /// <summary>
    /// Replaces <see cref="ITicketStore"/> with the Postgres store, whichever of the base module and this provider registers first (the
    /// base module's default throws as unbound). The container must hold an <c>NpgsqlDataSource</c>; there is no in-memory fallback.
    /// </summary>
    public static IServiceCollection AddBazaarSupportPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.Replace(ServiceDescriptor.Singleton<ITicketStore>(sp => new PostgresTicketStore(sp.GetRequiredService<NpgsqlDataSource>())));
        return services;
    }
}
