using Bazaar.Secrets;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.ModulePermissions.Secrets;

/// <summary>
/// The guarded secret reader as a Bazaar Component (doc 48 section 1, <c>secret</c> class). It registers
/// <see cref="ModuleSecretReaderFactory"/>. The secret store is resolved when a reader is made, not at start, so a host
/// without a store fails only the module that asks.
/// </summary>
public sealed class ModuleSecretsComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "module-permissions-secrets",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["module-permissions", "secrets"],
        Provides: ["feature:module-permissions-secrets"],
        Description: "Guarded secret reads for hosted modules. A refused name never reaches the secret store.",
        Tags: ["security", "platform"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        services.AddSingleton(sp => new ModuleSecretReaderFactory(sp.GetRequiredService<IModulePermissionGate>(), sp));
    }
}

/// <summary>Makes the secret reader of one module.</summary>
public sealed class ModuleSecretReaderFactory(IModulePermissionGate gate, IServiceProvider services)
{
    /// <summary>A reader that demands each name from the gate before the store is asked.</summary>
    public ModuleSecretReader CreateFor(string moduleId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);
        return new ModuleSecretReader(gate, services.GetRequiredService<ISecretStore>(), moduleId);
    }
}
