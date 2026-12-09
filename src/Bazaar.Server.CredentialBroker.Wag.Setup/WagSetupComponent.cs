using Bazaar.Server.Modules.Health;
using Bazaar.Server.Security.Audit;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Identity.Signing;
using Cdax.Settings;
using Cdax.Setup;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.CredentialBroker.Wag.Setup;

/// <summary>
/// The setup wizard step of the optional WAG module (doc 97 "What adopting it would take" item 3, PROPOSED). Off by default and loaded only
/// when the operator installs the Wag module: it registers the <c>wag.*</c> install settings and the <c>wag.issuer</c> setup step. With it
/// absent or off nothing is registered and the wizard is unchanged. It depends softly on the module it configures, so it never starts a
/// second issuer; it only writes configuration.
/// </summary>
public sealed class WagSetupComponent : ICdaxModule
{
    /// <summary>The component id.</summary>
    public const string ModuleId = "credential-broker-wag-setup";

    /// <summary>The manifest, available without constructing the component.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: ModuleId,
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        SoftDependsOn: ["credential-broker-wag", "identity-signing", "audit", "setup", "settings"],
        Provides: ["feature:credential-broker-wag-setup"],
        EnabledByDefault: false,
        Description: "Optional setup wizard step for the Workload Authorization Grant module: issuer, assertion limits and the public JWKS to paste into an authorization server.",
        Tags: ["setup", "security", "identity", "optional"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISettingContribution, WagSetupSettingContribution>());
        services.AddSingleton<ISetupStep>(sp => new WagSetupStep(
            () => configuration["Bazaar:Host:DataRoot"] ?? throw new InvalidOperationException("Bazaar:Host:DataRoot is not set."),
            sp.GetService<ISigningKeyService>(),
            sp.GetService<IAuditLog>(),
            sp.GetService<TimeProvider>()));
    }
}
