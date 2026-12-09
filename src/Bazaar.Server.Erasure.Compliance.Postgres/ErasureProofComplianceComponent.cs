using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Erasure.Compliance.Postgres;

/// <summary>
/// Provides <see cref="Bazaar.Server.Compliance.IErasureProofSource"/> from the audit chain (doc 48 sections 9 and 12). It needs the shared
/// <c>NpgsqlDataSource</c> from the host. The signer is optional: without an <see cref="Bazaar.Erasure.IErasureProofSigner"/> the source
/// counts proofs but verifies none.
/// </summary>
public sealed class ErasureProofComplianceComponent : ICdaxModule
{
    /// <summary>The manifest, available without constructing the component.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "erasure-proof-compliance",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        SoftDependsOn: ["compliance", "erasure"],
        Provides: ["provider:erasure-proof-compliance"],
        Description: "Erasure proof counts (issued and verified) for compliance reports.",
        Tags: ["erasure", "compliance", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        services.TryAddSingleton<Bazaar.Server.Compliance.IErasureProofSource, PostgresErasureProofSource>();
    }
}
