using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Secrets.Keyring;

/// <summary>
/// The Linux Secret Service (libsecret) keyring module (doc 61 Q2). It registers the keyring that seals the <c>file</c> key file, on Linux
/// only, with the <c>secret-tool</c> path from <c>Bazaar:Identity:SecretToolPath</c>. It registers no KEK kind: the keyring wraps the
/// <c>file</c> provider's key, it does not replace it.
/// </summary>
public sealed class KeyringKekComponent : ICdaxModule
{
    /// <summary>The configuration key holding the absolute path of <c>secret-tool</c> (same key the KEK module reads).</summary>
    public const string SecretToolPathKey = "Bazaar:Identity:SecretToolPath";

    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "identity-kek-keyring",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["identity-kek"],
        Provides: ["identity:kek:keyring:secret-service"],
        Description: "Linux Secret Service KEK provider that seals the file key through secret-tool.",
        Tags: ["identity", "secrets", "provider"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        if (!OperatingSystem.IsLinux())
            return;
        var secretToolPath = configuration[SecretToolPathKey];
        services.AddSingleton<IKekKeyring>(_ => new SecretServiceKekKeyring(new ProcessSecretToolRunner(secretToolPath)));
    }
}
