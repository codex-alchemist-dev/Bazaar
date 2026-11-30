using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Athanor.Vault;

/// <summary>The athanor-vault component (Feature). It registers no services yet; the feature's services are added here as they land.</summary>
public sealed class AthanorVaultComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "athanor-vault",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        // Without vault or git the Vault workspace answers unavailable (editor.unavailable); without athanor there is no editor to adapt and it stays idle.
        SoftDependsOn: ["athanor", "vault", "git"],
        Provides: ["feature:athanor-vault"],
        Description: "Vault-backed storage for the Athanor editor. Registers no services yet; its save and draft services will be added.",
        Tags: ["vault", "coding"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
    }
}
