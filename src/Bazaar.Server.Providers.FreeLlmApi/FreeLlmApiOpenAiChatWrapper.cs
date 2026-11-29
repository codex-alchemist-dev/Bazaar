using Bazaar.Server.Gateway.Adapters;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.Gateway.FreeLlmApi;

/// <summary>
/// Wraps the openai_chat adapter with FreeLLMAPI routing. Registered by <see cref="FreeLlmApiComponent"/> only when FreeLLMAPI is
/// enabled, so a disabled FreeLLMAPI never reaches this code.
/// </summary>
internal sealed class FreeLlmApiOpenAiChatWrapper : IOpenAiChatAdapterWrapper
{
    public IModelAdapter Wrap(IModelAdapter adapter, IServiceProvider services) =>
        FreeLlmApiWiring.WrapOpenAiAdapter(
            adapter,
            services.GetRequiredService<IOptions<FreeLlmApiOptions>>().Value,
            services.GetRequiredService<IOpenAiChatAdapterFactory>(),
            services.GetRequiredKeyedService<HttpClient>(FreeLlmApiComponent.HttpClientKey),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<FreeLlmApiRoutingDiagnostics>());
}
