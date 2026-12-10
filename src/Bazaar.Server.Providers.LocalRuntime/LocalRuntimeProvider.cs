using Bazaar.Contracts.Gateway;
using Bazaar.Server.Gateway.Data;
using Bazaar.Server.Gateway.Policy;

namespace Bazaar.Server.Gateway.LocalRuntime;

/// <summary>
/// The config-defined local runtime provider, its models and their routes. They live in memory, built from
/// <see cref="LocalRuntimeOptions"/>, so no migration or database seed is needed and a disabled config leaves no row behind.
/// </summary>
public static class LocalRuntimeProvider
{
    /// <summary>The provider id (doc 05, "Local runtime source"). Model refs read <c>local-runtime:&lt;model&gt;</c>.</summary>
    public const string ProviderId = "local-runtime";

    /// <summary>The provider kind (doc 05 provider kinds).</summary>
    public const string Kind = "local";

    /// <summary>The adapter name the adapter registry keys on. No wire code of its own: the existing OpenAI chat adapter.</summary>
    public const string AdapterName = "openai_chat";

    /// <summary>
    /// The provider's secret reference when a key is configured. It has the <c>secret://bazaar/providers/</c> shape that
    /// <see cref="CredentialKinds"/> requires. With no key configured the provider carries no reference (auth <c>none</c>).
    /// </summary>
    public const string SecretRef = "secret://bazaar/providers/local-runtime/api-key";

    /// <summary>The model family class of every model of this source.</summary>
    public const string Family = "local";

    /// <summary>The auth kind with no key.</summary>
    public const string AuthNone = "none";
}

/// <summary>
/// Overlays the config-defined local runtime provider, models and routes on another directory. Lookups for anything else go to
/// the inner directory unchanged. A config route wins over a stored route of the same name. Models carry the <c>native</c>
/// identity.
/// </summary>
public sealed class LocalRuntimeGatewayDirectory : IGatewayDirectory
{
    private readonly IGatewayDirectory _inner;
    private readonly GwProvider _provider;
    private readonly Dictionary<ModelRef, GwModel> _models = [];
    private readonly Dictionary<string, GwRoute> _routes = new(StringComparer.Ordinal);

    /// <param name="options">Must be enabled and valid (the validator runs at start).</param>
    public LocalRuntimeGatewayDirectory(IGatewayDirectory inner, LocalRuntimeOptions options, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(time);
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));

        var now = time.GetUtcNow();
        _provider = new GwProvider(
            LocalRuntimeProvider.ProviderId,
            Kind: LocalRuntimeProvider.Kind,
            Adapter: LocalRuntimeProvider.AdapterName,
            BaseUrl: options.BaseUrl.TrimEnd('/'),
            AuthKind: options.HasApiKey ? "api_key" : LocalRuntimeProvider.AuthNone,
            SecretRef: options.HasApiKey ? LocalRuntimeProvider.SecretRef : null,
            HeadersJson: "{}",
            ProxyRef: null,
            TermsAckAt: null,
            Enabled: true);

        foreach (var modelId in options.EffectiveModels())
        {
            var member = new ModelRef(LocalRuntimeProvider.ProviderId, modelId);
            _models[member] = new GwModel(
                member.ProviderId,
                member.ModelId,
                LocalRuntimeProvider.Family,
                GatewayIdentity.Native,
                "{}",
                GwModel.StatusAvailable,
                now,
                now,
                "config");
            _routes[modelId] = new GwRoute(modelId, RouteStrategy.Priority, [member], []);
        }
    }

    public ValueTask<GwProvider?> GetProviderAsync(string providerId, CancellationToken cancellationToken) =>
        providerId == LocalRuntimeProvider.ProviderId
            ? ValueTask.FromResult<GwProvider?>(_provider)
            : _inner.GetProviderAsync(providerId, cancellationToken);

    public ValueTask<GwModel?> GetModelAsync(ModelRef model, CancellationToken cancellationToken) =>
        _models.TryGetValue(model, out var found)
            ? ValueTask.FromResult<GwModel?>(found)
            : _inner.GetModelAsync(model, cancellationToken);

    public ValueTask<GwRoute?> GetRouteAsync(string routeId, CancellationToken cancellationToken) =>
        _routes.TryGetValue(routeId, out var found)
            ? ValueTask.FromResult<GwRoute?>(found)
            : _inner.GetRouteAsync(routeId, cancellationToken);
}
