using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Embeddings;

/// <summary>The gateway embedding provider module (blocked on the gateway's embeddings call).</summary>
public sealed class EmbeddingsGatewayComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "embeddings.gateway",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        SoftDependsOn: ["embeddings"],
        Provides: ["embeddings:provider:gateway"],
        Description: "Embedding provider that would route embedding calls through the model gateway; blocked until the gateway supports embeddings.",
        Tags: ["ai-gateway", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IEmbeddingProviderFactory, GatewayEmbeddingProviderFactory>());
    }
}
