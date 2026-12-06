using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.AgentSafety.Postgres;

/// <summary>
/// The Postgres provider component of the agent-safety module. Replaces the in-memory nonce and containment record stores with the Postgres ones. It needs an <c>NpgsqlDataSource</c> in the container, supplied by the host.
/// </summary>
public sealed class AgentSafetyPostgresComponent : ICdaxModule
{
    /// <summary>The manifest, available without constructing the component.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "agent-safety-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        // Soft: an operator may switch the feature off, and the provider must then idle instead of failing the graph. Every registration here is a
        // Replace or a TryAdd with no competing default, so the order against the feature does not matter.
        DependsOn: [],
        SoftDependsOn: ["agent-safety"],
        Provides: ["provider:agent-safety-postgres"],
        Description: "Postgres provider for agent safety, storing the release nonces and the auto-containment records.",
        Tags: ["safety", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddBazaarAgentSafetyPostgres();
    }
}
