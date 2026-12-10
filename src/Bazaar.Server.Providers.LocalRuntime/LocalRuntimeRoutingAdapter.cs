using Bazaar.Contracts.Gateway;
using Bazaar.Server.Gateway.Adapters;

namespace Bazaar.Server.Gateway.LocalRuntime;

/// <summary>
/// Wraps the openai_chat adapter. Calls to the configured local runtime base URL go through a dedicated adapter that carries the
/// local timeout and in-flight cap. Every other base URL passes through to the standard adapter untouched.
/// </summary>
public sealed class LocalRuntimeRoutingAdapter(IModelAdapter standard, IModelAdapter localRuntime, string localRuntimeBaseUrl) : IModelAdapter, IEmbeddingAdapter
{
    private readonly IModelAdapter _standard = standard ?? throw new ArgumentNullException(nameof(standard));
    private readonly IModelAdapter _localRuntime = localRuntime ?? throw new ArgumentNullException(nameof(localRuntime));
    private readonly string _baseUrl = Normalize(localRuntimeBaseUrl);

    public AdapterKind Kind => AdapterKind.OpenAiChat;

    public IAsyncEnumerable<ModelEvent> StreamAsync(ProviderEndpoint endpoint, ModelRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        return (IsLocal(endpoint) ? _localRuntime : _standard).StreamAsync(endpoint, request, ct);
    }

    public Task<EmbeddingOutcome> EmbedAsync(ProviderEndpoint endpoint, EmbeddingRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        var target = IsLocal(endpoint) ? _localRuntime : _standard;
        return target is IEmbeddingAdapter embedder
            ? embedder.EmbedAsync(endpoint, request, ct)
            : Task.FromResult<EmbeddingOutcome>(new EmbeddingOutcome.Failed(new ModelEvent.Failure("provider_error", "The adapter cannot embed.")));
    }

    private bool IsLocal(ProviderEndpoint endpoint) =>
        string.Equals(Normalize(endpoint.BaseUrl), _baseUrl, StringComparison.OrdinalIgnoreCase);

    private static string Normalize(string baseUrl) => (baseUrl ?? "").TrimEnd('/');
}
