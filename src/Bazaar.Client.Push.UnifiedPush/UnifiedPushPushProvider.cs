namespace Bazaar.Client.Push.UnifiedPush;

/// <summary>
/// The UnifiedPush push provider (<c>android.push_provider</c> = <c>unifiedpush</c>). It registers the distributor's endpoint as the
/// wake-up address and carries no message content (doc 29, Background delivery).
/// </summary>
public sealed class UnifiedPushPushProvider : IPushProvider
{
    private readonly IUnifiedPushDistributor _distributor;

    public UnifiedPushPushProvider(IUnifiedPushDistributor distributor)
    {
        ArgumentNullException.ThrowIfNull(distributor);
        _distributor = distributor;
    }

    /// <inheritdoc />
    public string Name => "unifiedpush";

    /// <inheritdoc />
    /// <exception cref="InvalidOperationException">
    /// No distributor is registered, or the endpoint is not an absolute http or https URL.
    /// </exception>
    public async Task<string> RegisterAsync(CancellationToken ct)
    {
        var endpoint = await _distributor.GetEndpointAsync(ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(endpoint))
        {
            throw new InvalidOperationException("No UnifiedPush distributor is registered on this device.");
        }

        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            throw new InvalidOperationException("The UnifiedPush endpoint is not an absolute http or https URL.");
        }

        return endpoint;
    }
}
