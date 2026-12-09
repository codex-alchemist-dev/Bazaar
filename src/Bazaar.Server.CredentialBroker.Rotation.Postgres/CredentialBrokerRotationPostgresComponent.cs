using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.CredentialBroker.Rotation.Postgres;

/// <summary>
/// The host-side provider of the credential broker's rotation seams (doc 48 section 10, PROPOSED): the KEK rotation target and the secret store
/// provider that opens wraps under both KEKs while a candidate is staged, the scope secret sample source, the GitHub App roster and the
/// manual-upload App key issuer with its owner-only routes. Every seam is off until its operator setting is present (section
/// <c>Bazaar:CredentialBroker:Rotation</c>), and a class whose seams are missing is not offered.
/// </summary>
public sealed class CredentialBrokerRotationPostgresComponent : ICdaxModule
{
    /// <summary>The component id.</summary>
    public const string ModuleId = "credential-broker-rotation-postgres";

    /// <summary>The manifest, available without constructing the component.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: ModuleId,
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        SoftDependsOn: ["credential-broker", "credential-broker-postgres", "secrets", "secrets-postgres", "identity", "identity-kek", "audit"],
        Provides: ["provider:credential-broker-rotation-postgres"],
        Description: "Host seams of the credential broker's rotation classes: KEK rotation target, scope secret samples, GitHub App roster, and the owner's manual App key upload.",
        Tags: ["secrets", "security", "data", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        services.AddBazaarCredentialBrokerRotationPostgres(configuration);
    }
}
