using Bazaar.Server.Portability.Sandbox;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Portability;

/// <summary>
/// The Bazaar importer modules as a Bazaar Component (doc 44 section 8.3). It contributes this assembly to the parser child, so the
/// child can load the importers in it. The importers themselves run only inside the sandbox.
/// </summary>
public sealed class PortabilityImportersComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "portability-importers",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["portability-importers:docx"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddSingleton(new ParserImporterAssembly(typeof(PortabilityImportersComponent).Assembly.Location));
    }
}
