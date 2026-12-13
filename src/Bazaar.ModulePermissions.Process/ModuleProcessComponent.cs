using System.Collections.Concurrent;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.ModulePermissions.Process;

/// <summary>
/// The guarded process runner as a Bazaar Component (doc 48 section 1, <c>process</c> class). It registers
/// <see cref="ModuleProcessRunnerFactory"/>. The program catalog comes from
/// <c>Bazaar:ModulePermissions:Process:Programs:&lt;name&gt;:Executable</c> and <c>:WorkingDirectory</c> (full paths); with none
/// configured no program can be started.
/// </summary>
public sealed class ModuleProcessComponent : ICdaxModule
{
    /// <summary>Configuration section that holds the program catalog.</summary>
    public const string ProgramsSection = "Bazaar:ModulePermissions:Process:Programs";

    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "module-permissions-process",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["module-permissions"],
        Provides: ["feature:module-permissions-process"],
        Description: "Guarded process start for hosted modules. A module names a catalog program, never a path.",
        Tags: ["security", "platform"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        var programs = new Dictionary<string, ModuleProgram>(StringComparer.Ordinal);
        foreach (var entry in configuration.GetSection(ProgramsSection).GetChildren())
        {
            var exe = entry["Executable"];
            var cwd = entry["WorkingDirectory"];
            if (!string.IsNullOrWhiteSpace(exe) && !string.IsNullOrWhiteSpace(cwd))
            {
                programs[entry.Key] = new ModuleProgram(exe, cwd);
            }
        }

        var catalog = new ModuleProgramCatalog(programs);
        services.AddSingleton(catalog);
        services.AddSingleton(sp => new ModuleProcessRunnerFactory(sp.GetRequiredService<IModulePermissionGate>(), catalog));
    }
}

/// <summary>Makes the process runner of one module. One runner per module id.</summary>
public sealed class ModuleProcessRunnerFactory(IModulePermissionGate gate, ModuleProgramCatalog catalog, ModuleProcessOptions? options = null)
{
    private readonly ConcurrentDictionary<string, ModuleProcessRunner> _byModule = new(StringComparer.Ordinal);

    /// <summary>The runner for <paramref name="moduleId"/>. Every run asks the gate first.</summary>
    public ModuleProcessRunner CreateFor(string moduleId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);
        return _byModule.GetOrAdd(moduleId, id => new ModuleProcessRunner(gate, id, catalog, options));
    }
}
