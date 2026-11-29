using Bazaar.Server.Gateway.Adapters.Anthropic;
using Bazaar.Server.Gateway.Adapters.Gemini;
using Bazaar.Server.Gateway.Adapters.OpenAi;

namespace Bazaar.Server.Gateway.Catalogue.Tests;

/// <summary>The three wire families' list readers, as their provider modules contribute them.</summary>
internal static class ModelListProtocols
{
    public static IEnumerable<IModelListProtocol> All { get; } =
        [new AnthropicModelListProtocol(), new GeminiModelListProtocol(), new OpenAiModelListProtocol()];
}
