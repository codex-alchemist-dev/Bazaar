using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Constellation.GraphRetrieval;

/// <summary>
/// Composes the multi-core CPU graph kernel as the Constellation's <see cref="IGraphKernel"/> (doc 19: graph retrieval is part of
/// the Constellation feature; doc 64). A GPU provider registers its own kernel first and wins, because this uses TryAdd.
/// </summary>
public sealed class GraphRetrievalCpuComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "constellation.graph-retrieval.cpu",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        Provides: ["provider:graph-kernel-cpu"],
        Description: "The multi-core CPU graph kernel for Constellation graph retrieval.",
        Tags: ["constellation", "provider"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        services.TryAddSingleton<IGraphKernel>(_ => new CpuGraphKernel());
    }
}
