using Bazaar.Server.Gateway.Adapters;

namespace Bazaar.Server.Gateway.Adapters.OpenAi;

/// <summary>The plain OpenAI-compatible chat adapter, built for the HTTP client and clock the caller passes.</summary>
public sealed class OpenAiChatAdapterFactory : IOpenAiChatAdapterFactory
{
    public IModelAdapter Create(HttpClient http, TimeProvider time) => new OpenAiChatAdapter(http, time);
}
