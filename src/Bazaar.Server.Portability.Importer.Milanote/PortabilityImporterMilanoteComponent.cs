using Bazaar.Server.Modules.Health;
using Bazaar.Server.Portability.Sandbox;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Portability;

/// <summary>
/// The Milanote importer module (doc 44 sections 8.3 and 9, decision D3). It contributes its own assembly to the parser child,
/// so the child can load this importer. The importer runs only inside the sandbox.
/// </summary>
public sealed class PortabilityImporterMilanoteComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "portability-importer-milanote",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["portability-importers:milanote"],
        EnabledByDefault: false,
        Description: "Imports Milanote board exports into Bazaar, running only inside the parser sandbox.",
        Tags: ["portability", "integration"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddSingleton(new ParserImporterAssembly(typeof(PortabilityImporterMilanoteComponent).Assembly.Location));
    }
}
