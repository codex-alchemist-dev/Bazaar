using Bazaar.Resilience;
using Bazaar.Server.Gateway.Adapters;
using Bazaar.Server.Gateway.Pipeline;
using Bazaar.Server.Gateway.Policy;
using Bazaar.Server.Secrets;

namespace Bazaar.Server.Gateway.LocalRuntime;

/// <summary>
/// The local runtime pieces the host composes. Each factory returns the unchanged inner piece when the source is disabled, so a
/// disabled config adds no provider, reads no secret and gives no traffic any special handling.
/// </summary>
public static class LocalRuntimeWiring
{
    public static IGatewayDirectory CreateDirectory(IGatewayDirectory inner, LocalRuntimeOptions options, TimeProvider time) =>
        options.Enabled ? new LocalRuntimeGatewayDirectory(inner, options, time) : inner;

    /// <summary>The secret source for the key. With no key configured there is nothing to serve, so the fallback stays.</summary>
    public static IProviderSecretSource CreateProviderSecretSource(LocalRuntimeOptions options, ISecretResolver resolver, IProviderSecretSource fallback, IProviderKeyReferences? keys = null) =>
        options.Enabled && options.HasApiKey ? new LocalRuntimeSecretSource(options.ApiKey, resolver, fallback, keys) : fallback;

    /// <summary>
    /// The HTTP client for local runtime calls. Its timeout is the configured <c>TimeoutSeconds</c> and its in-flight cap is the
    /// configured <c>MaxConcurrency</c>. The resilience floor still applies on top (doc 05, "Outbound resilience").
    /// </summary>
    public static HttpClient CreateHttpClient(LocalRuntimeOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var limit = TimeSpan.FromSeconds(Math.Max(1, options.TimeoutSeconds));
        var profile = new HttpResilienceProfile
        {
            Mode = HttpResilienceMode.Request,
            TotalTimeout = limit,
            AttemptTimeout = limit,
            IdleTimeout = limit,
            // A local runtime that is busy or down is not helped by a retry, and a retry would repeat a slow generation.
            MaxRetries = 0,
            NonIdempotent = NonIdempotentRetry.NotProcessedOnly,
            MaxConcurrency = Math.Max(1, options.MaxConcurrency),
            // A call waits for the one free slot instead of being refused; the floor caps the wait.
            QueueTimeout = HttpResilienceFloor.MaxQueueTimeout,
        };
        return ResilientHttpClient.Create("local-runtime", profile);
    }

    /// <summary>
    /// Wraps the openai_chat adapter when enabled; returns <paramref name="standard"/> unchanged otherwise. Calls to the local
    /// runtime's base URL go through a plain OpenAI adapter on <paramref name="localRuntimeHttp"/>, built by <paramref name="openAi"/>.
    /// </summary>
    public static IModelAdapter WrapOpenAiAdapter(
        IModelAdapter standard,
        LocalRuntimeOptions options,
        IOpenAiChatAdapterFactory openAi,
        HttpClient localRuntimeHttp,
        TimeProvider time) =>
        options.Enabled
            ? new LocalRuntimeRoutingAdapter(standard, openAi.Create(localRuntimeHttp, time), options.BaseUrl)
            : standard;
}
