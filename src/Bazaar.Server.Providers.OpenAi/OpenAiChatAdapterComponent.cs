using Bazaar.Degradation;
using Bazaar.Server.Gateway.Adapters;
using Bazaar.Server.Gateway.Catalogue;
using Bazaar.Server.Gateway.Policy;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Gateway.Adapters.OpenAi;

/// <summary>
/// The OpenAI-compatible chat wire-family adapter as a Bazaar Component (docs/design/05-model-gateway.md,
/// docs/design/BAZAAR-COMPONENTS.md). It registers the plain adapter and the factory that neutral code uses. A registered
/// <see cref="IOpenAiChatAdapterWrapper"/> (FreeLLMAPI routing, when enabled) wraps the plain adapter.
/// </summary>
public sealed class OpenAiChatAdapterComponent : ICdaxModule
{
    /// <summary>The adapter name stored on provider rows.</summary>
    public const string WireName = "openai_chat";

    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "adapter-openai-chat",
        Version: "0.1.0",
        Kind: ComponentKind.Adapter,
        DependsOn: [],
        // Without the gateway nothing reads the adapter registration, so the adapter and its factory sit idle and the module still starts.
        SoftDependsOn: ["gateway"],
        Provides: ["gateway:adapter:" + WireName],
        Description: "Wire adapter for OpenAI-compatible chat APIs, which FreeLLMAPI routing can wrap.",
        Tags: ["ai-gateway", "provider"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        // The gateway builds its adapter registry from ModelAdapterRegistration. With no gateway the registration is never read
        // (idle); the need is declared so health can say so.
        services.AddDegradationNeed(Manifest.Id, "adapter-registration", typeof(IGatewayDirectory), typeof(IOpenAiChatAdapterFactory));
        services.AddSingleton<IOpenAiChatAdapterFactory, OpenAiChatAdapterFactory>();
        services.AddSingleton(new ModelAdapterRegistration(WireName, CreateAdapter));
        services.AddSingleton<IModelListProtocol>(new OpenAiModelListProtocol());
    }

    private static IModelAdapter CreateAdapter(IServiceProvider sp)
    {
        var plain = sp.GetRequiredService<IOpenAiChatAdapterFactory>()
            .Create(sp.GetRequiredService<HttpClient>(), sp.GetRequiredService<TimeProvider>());

        // Wrappers are neutral features (FreeLLMAPI routing, the local runtime). Each one registered wraps the adapter in
        // registration order; a wrapper that resolved to null (a missing need) is skipped. With none, the plain adapter is the registration.
        var adapter = plain;
        foreach (var wrapper in sp.GetServices<IOpenAiChatAdapterWrapper>())
        {
            adapter = wrapper?.Wrap(adapter, sp) ?? adapter;
        }

        return adapter;
    }
}
