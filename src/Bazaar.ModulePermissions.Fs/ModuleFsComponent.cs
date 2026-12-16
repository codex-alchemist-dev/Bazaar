using System.Collections.Concurrent;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.ModulePermissions.Fs;

/// <summary>
/// The guarded file system as a Bazaar Component (doc 48 section 1, <c>fs</c> class). It registers
/// <see cref="ModuleFileSystemFactory"/>, the one way a hosted module gets file access. The roots come from
/// <c>Bazaar:ModulePermissions:Fs:Roots:&lt;name&gt;</c> (an absolute directory each); with none configured every access is refused.
/// </summary>
public sealed class ModuleFsComponent : ICdaxModule
{
    /// <summary>Configuration section that holds the named roots.</summary>
    public const string RootsSection = "Bazaar:ModulePermissions:Fs:Roots";

    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "module-permissions-fs",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["module-permissions"],
        Provides: ["feature:module-permissions-fs"],
        Description: "Guarded file access for hosted modules. Every path is demanded from the permission gate first.",
        Tags: ["security", "platform"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        var roots = new ModuleFsRoots(configuration.GetSection(RootsSection).GetChildren()
            .Where(c => !string.IsNullOrWhiteSpace(c.Value))
            .Select(c => new KeyValuePair<string, string>(c.Key, c.Value!)));
        services.AddSingleton(roots);
        services.AddSingleton(sp => new ModuleFileSystemFactory(sp.GetRequiredService<IModulePermissionGate>(), roots));
    }
}

/// <summary>Makes the guarded file system of one module. One instance per module id, so the root quota is counted once.</summary>
public sealed class ModuleFileSystemFactory(IModulePermissionGate gate, ModuleFsRoots roots, ModuleFsOptions? options = null)
{
    private readonly ConcurrentDictionary<string, ModuleFileSystem> _byModule = new(StringComparer.Ordinal);

    /// <summary>The file system for <paramref name="moduleId"/>. Every call on it asks the gate first.</summary>
    public ModuleFileSystem CreateFor(string moduleId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);
        return _byModule.GetOrAdd(moduleId, id => new ModuleFileSystem(gate, id, roots, options));
    }
}
