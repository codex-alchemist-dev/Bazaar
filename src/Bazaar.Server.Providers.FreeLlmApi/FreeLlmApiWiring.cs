using Bazaar.Resilience;
using Bazaar.Server.Gateway.Adapters;
using Bazaar.Server.Gateway.Pipeline;
using Bazaar.Server.Gateway.Policy;
using Bazaar.Server.Secrets;

namespace Bazaar.Server.Gateway.FreeLlmApi;

/// <summary>
/// The FreeLLMAPI pieces the host composes. Each factory returns the unchanged inner piece when FreeLLMAPI is disabled, so a
/// disabled config adds no provider, reads no secret and gives no FreeLLMAPI traffic any special handling.
/// </summary>
public static class FreeLlmApiWiring
{
    public static IGatewayDirectory CreateDirectory(IGatewayDirectory inner, FreeLlmApiOptions options, TimeProvider time) =>
        options.Enabled ? new FreeLlmApiGatewayDirectory(inner, options, time) : inner;

    public static IProviderSecretSource CreateProviderSecretSource(FreeLlmApiOptions options, ISecretResolver resolver, IProviderSecretSource fallback, IProviderKeyReferences? keys = null) =>
        options.Enabled ? new FreeLlmApiSecretSource(options.ApiKey, resolver, fallback, keys) : fallback;

    /// <summary>The HTTP client for FreeLLMAPI calls. Its timeout is the configured <c>TimeoutSeconds</c>.</summary>
    public static HttpClient CreateHttpClient(FreeLlmApiOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        // The configured TimeoutSeconds stays the whole-call limit, as before; the guard adds retries before a response, a breaker and a cap.
        var limit = TimeSpan.FromSeconds(Math.Max(1, options.TimeoutSeconds));
        var profile = new HttpResilienceProfile
        {
            Mode = HttpResilienceMode.Request,
            TotalTimeout = limit,
            AttemptTimeout = limit,
            IdleTimeout = limit,
            MaxRetries = 2,
            NonIdempotent = NonIdempotentRetry.NotProcessedOnly,
            MaxConcurrency = 64,
        };
        return ResilientHttpClient.Create("freellmapi", profile);
    }

    /// <summary>
    /// Wraps the openai_chat adapter when enabled; returns <paramref name="standard"/> unchanged otherwise. The FreeLLMAPI side is a
    /// plain OpenAI adapter on <paramref name="freeLlmApiHttp"/>, built by <paramref name="openAi"/>.
    /// </summary>
    public static IModelAdapter WrapOpenAiAdapter(
        IModelAdapter standard,
        FreeLlmApiOptions options,
        IOpenAiChatAdapterFactory openAi,
        HttpClient freeLlmApiHttp,
        TimeProvider time,
        FreeLlmApiRoutingDiagnostics diagnostics) =>
        options.Enabled
            ? new FreeLlmApiRoutingAdapter(standard, openAi.Create(freeLlmApiHttp, time), options.BaseUrl, diagnostics)
            : standard;
}
