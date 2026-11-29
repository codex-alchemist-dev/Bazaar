namespace Bazaar.Server.Gateway.Adapters;

/// <summary>
/// Builds a plain OpenAI-compatible chat adapter for a given HTTP client, so neutral code (FreeLLMAPI routing) can ask the OpenAI
/// provider for one without referencing it. Implemented by <c>Bazaar.Server.Providers.OpenAi</c>, registered by its component.
/// </summary>
public interface IOpenAiChatAdapterFactory
{
    IModelAdapter Create(HttpClient http, TimeProvider time);
}

/// <summary>
/// Lets a neutral feature wrap the <c>openai_chat</c> adapter that the OpenAI provider registers. The provider applies each wrapper
/// it finds when it builds that registration, and returns the plain adapter when none is registered. FreeLLMAPI registers one only
/// when it is enabled.
/// </summary>
public interface IOpenAiChatAdapterWrapper
{
    IModelAdapter Wrap(IModelAdapter adapter, IServiceProvider services);
}
