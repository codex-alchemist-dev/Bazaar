using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Embeddings;

/// <summary>The OpenAI-compatible (remote HTTP) embedding provider module.</summary>
public sealed class EmbeddingsRemoteComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "embeddings.remote",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        SoftDependsOn: ["embeddings"],
        Provides: ["embeddings:provider:openai-compatible"],
        Description: "Embedding provider for any OpenAI-compatible HTTP endpoint, so operators can use a remote embedding model.",
        Tags: ["memory", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IEmbeddingProviderFactory, OpenAiCompatibleEmbeddingProviderFactory>());
    }
}
