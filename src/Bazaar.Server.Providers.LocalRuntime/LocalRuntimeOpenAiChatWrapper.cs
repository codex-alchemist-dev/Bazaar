using Bazaar.Degradation;
using Bazaar.Server.Gateway.Adapters;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.Gateway.LocalRuntime;

/// <summary>
/// Wraps the openai_chat adapter with the local runtime's client. Registered by <see cref="LocalRuntimeComponent"/> only when the
/// source is enabled, so a disabled source never reaches this code.
/// </summary>
internal sealed class LocalRuntimeOpenAiChatWrapper : IOpenAiChatAdapterWrapper
{
    public IModelAdapter Wrap(IModelAdapter adapter, IServiceProvider services) =>
        // The factory belongs to the OpenAI adapter module. Without it there is nothing to route through, so the adapter stays as it is.
        services.GetOptional<IOpenAiChatAdapterFactory>("local-runtime", "routing") is not { } openAi
            ? adapter
            : LocalRuntimeWiring.WrapOpenAiAdapter(
                adapter,
                services.GetRequiredService<IOptions<LocalRuntimeOptions>>().Value,
                openAi,
                services.GetRequiredKeyedService<HttpClient>(LocalRuntimeComponent.HttpClientKey),
                services.GetRequiredService<TimeProvider>());
}
