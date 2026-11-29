using System.Net.Http.Headers;
using Bazaar.Server.Gateway.Data;
using Bazaar.Server.Gateway.Pipeline;

namespace Bazaar.Server.Gateway.Catalogue;

/// <summary>
/// Reads a provider's own model list over HTTP. The vendor-specific parts (URL, auth headers, paging and body parsing) come from the
/// <see cref="IModelListProtocol"/> whose <see cref="IModelListProtocol.WireName"/> matches the provider's adapter. A provider module
/// contributes that protocol beside its adapter. An adapter with no protocol answers null. The key is resolved only to set the header and is
/// never logged or put in a URL. A listing stops after <see cref="MaxPages"/> pages. The injected <see cref="HttpClient"/> must have a timeout.
/// </summary>
public sealed class HttpProviderModelLister(
    ICatalogueStore store,
    IProviderSecretSource secrets,
    HttpClient http,
    IEnumerable<IModelListProtocol> protocols) : IProviderModelLister
{
    /// <summary>Upper bound on pages read for one provider, so a server that never ends its cursor cannot hold a refresh forever.</summary>
    public const int MaxPages = 20;

    private readonly Dictionary<string, IModelListProtocol> _protocols = protocols.ToDictionary(p => p.WireName, StringComparer.Ordinal);

    public async Task<IReadOnlyList<string>?> ListModelIdsAsync(string providerId, CancellationToken cancellationToken = default)
    {
        var providers = await store.ListProvidersAsync(cancellationToken).ConfigureAwait(false);
        var provider = providers.FirstOrDefault(p => string.Equals(p.Id, providerId, StringComparison.Ordinal));
        if (provider is null || !_protocols.TryGetValue(provider.Adapter, out var protocol))
        {
            return null;
        }

        string? key = null;
        if (!string.IsNullOrEmpty(provider.SecretRef))
        {
            key = await secrets.ResolveAsync(provider.SecretRef, cancellationToken).ConfigureAwait(false);
            if (key is null)
            {
                return null;
            }
        }

        var baseUrl = provider.BaseUrl.TrimEnd('/');
        var ids = new List<string>();
        string? cursor = null;
        for (var pageNumber = 0; pageNumber < MaxPages; pageNumber++)
        {
            var page = await ReadPageAsync(protocol, baseUrl, key, cursor, cancellationToken).ConfigureAwait(false);
            if (page is null)
            {
                return null;
            }

            ids.AddRange(page.Ids);
            if (page.NextCursor is null)
            {
                return ids;
            }

            cursor = page.NextCursor;
        }

        // The cursor never ended. A partial list would wrongly mark the rest missing, so it counts as a failed read.
        return null;
    }

    private async Task<ModelListPage?> ReadPageAsync(IModelListProtocol protocol, string baseUrl, string? key, string? cursor, CancellationToken cancellationToken)
    {
        var uri = protocol.BuildPageUri(baseUrl, cursor);
        if (uri is null)
        {
            return null;
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        protocol.ApplyHeaders(request, key);

        try
        {
            using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return protocol.TryReadPage(body, out var page) ? page : null;
        }
        catch (HttpRequestException)
        {
            return null;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }
}
