using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.ModulePermissions.Http;

/// <summary>
/// The guarded HTTP stack as a Bazaar Component (doc 48 section 1, <c>network</c> class). It registers
/// <see cref="ModuleHttpHandlerFactory"/>, the one way a hosted module gets an HTTP handler. The handler is the enforcement point; the module (or its resilience wrapper) builds the client on top of it.
/// </summary>
public sealed class ModuleHttpComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "module-permissions-http",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["module-permissions"],
        Provides: ["feature:module-permissions-http"],
        Description: "Guarded HTTP for hosted modules. Each request host and each dialled address is demanded from the gate.",
        Tags: ["security", "platform"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        services.AddSingleton(sp => new ModuleHttpHandlerFactory(sp.GetRequiredService<IModulePermissionGate>()));
    }
}

/// <summary>Makes the guarded HTTP handler of one module.</summary>
public sealed class ModuleHttpHandlerFactory(IModulePermissionGate gate, ModuleHostResolver? resolver = null)
{
    /// <summary>A handler whose requests pass the gate. The caller wraps it in an <see cref="HttpClient"/> and disposes it.</summary>
    public HttpMessageHandler CreateHandlerFor(string moduleId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);
        return ModuleHttp.CreateHandler(gate, moduleId, resolver);
    }
}
