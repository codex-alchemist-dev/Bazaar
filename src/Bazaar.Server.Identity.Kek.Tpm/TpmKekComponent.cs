using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Identity.Kek.Tpm;

/// <summary>The TPM KEK provider module (doc 14). It registers the <c>tpm</c> kind; the kind is Linux-only and checks its OS when it opens.</summary>
public sealed class TpmKekComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "identity-kek-tpm",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["identity-kek"],
        Provides: ["identity:kek:kind:tpm"],
        Description: "TPM KEK provider that seals the key in a TPM. It is Linux only.",
        Tags: ["identity", "secrets", "provider"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        services.AddSingleton<IKekProviderRegistration, TpmKekRegistration>();
    }
}
