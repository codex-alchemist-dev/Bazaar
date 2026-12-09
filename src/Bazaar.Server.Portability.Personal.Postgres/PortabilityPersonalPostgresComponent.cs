using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.Portability.Personal.Postgres;

/// <summary>
/// The Postgres provider of the personal-field export: binds <see cref="IPersonalFieldSource"/> to <c>person_key</c> and
/// <c>gc_message_version</c>, plus the envelopes the owning modules contribute (<see cref="IPersonalFieldContributor"/>). It needs the shared <c>NpgsqlDataSource</c> from the host and adds no migration (it only reads tables other
/// modules own).
/// </summary>
public sealed class PortabilityPersonalPostgresComponent : ICdaxModule
{
    /// <summary>The manifest, available without constructing the component.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "portability-personal-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        SoftDependsOn: ["portability-personal"],
        Provides: ["provider:portability-personal-postgres"],
        Description: "Postgres provider for the personal-field export, reading per-person sealed GC bodies.",
        Tags: ["portability", "privacy", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
        // The base source reads subjects and GC bodies; the composite adds what the owning modules contribute (calendar, interrupts, mirror, council).
        services.TryAddSingleton<IPersonalFieldSource>(sp => new CompositePersonalFieldSource(
            new PostgresPersonalFieldSource(sp.GetRequiredService<NpgsqlDataSource>()),
            sp.GetServices<IPersonalFieldContributor>()));
    }
}
