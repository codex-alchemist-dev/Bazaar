using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Identity.Kek;

/// <summary>
/// The DPAPI KEK provider module (doc 14). It registers the <c>dpapi</c> kind and, on Windows only, the DPAPI keyring that seals the
/// <c>file</c> key file. On any other OS it registers nothing, so the kind fails at start with a clear error.
/// </summary>
public sealed class DpapiKekComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "identity-kek-dpapi",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["identity-kek"],
        Provides: ["identity:kek:kind:dpapi"],
        Description: "Windows DPAPI KEK provider that seals the file key with the Windows keyring. It registers nothing on other systems.",
        Tags: ["identity", "secrets", "provider"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        services.AddSingleton<IKekProviderRegistration, DpapiKekRegistration>();
        if (OperatingSystem.IsWindows())
            RegisterKeyring(services);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void RegisterKeyring(IServiceCollection services) =>
        services.AddSingleton<IKekKeyring>(_ => DpapiKekKeyring.Create());
}
