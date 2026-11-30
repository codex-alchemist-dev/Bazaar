using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Portability.Sandbox;

/// <summary>
/// The portability parser sandbox as a Bazaar Component (doc 44 section 8.3). It registers the runner, built from the importer
/// assemblies that the importer modules contribute, and the child executable's location. The runner fails closed when no importer
/// assembly is composed. The OS confinement provider is still chosen by the Host.
/// </summary>
public sealed class PortabilitySandboxComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "portability-sandbox",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["portability-sandbox:runner"],
        EnabledByDefault: false,
        Description: "Runs parser-based imports in a sandboxed child process built from the importer modules that contribute assemblies.",
        Tags: ["portability", "safety"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        // The child executable is copied next to the Host, because the sandbox project references it.
        services.TryAddSingleton(new ParserHostAssembly(Path.Combine(AppContext.BaseDirectory, "Bazaar.Server.Portability.ParserHost.dll")));
        services.TryAddSingleton(sp => new ParserSandboxRunner(BuildOptions(sp), sp.GetRequiredService<IParserConfinement>()));
    }

    /// <summary>Builds the sandbox options from the contributed importer and host assemblies. Fails closed when either is missing.</summary>
    private static ParserSandboxOptions BuildOptions(IServiceProvider sp)
    {
        var importers = sp.GetServices<ParserImporterAssembly>().Select(a => a.Path).Distinct(StringComparer.Ordinal).ToList();
        if (importers.Count == 0)
        {
            throw new InvalidOperationException("no parser importer assembly is composed; the parser sandbox refuses to run (fail closed)");
        }

        var host = sp.GetService<ParserHostAssembly>()
            ?? throw new InvalidOperationException("no parser host assembly is composed; the parser sandbox refuses to run (fail closed)");
        return new ParserSandboxOptions { ImporterAssemblies = importers, HostAssemblyPath = host.Path };
    }
}
