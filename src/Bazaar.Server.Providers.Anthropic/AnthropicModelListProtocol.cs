using System.Net.Http.Headers;
using System.Text.Json;
using Bazaar.Server.Gateway.Catalogue;

namespace Bazaar.Server.Gateway.Adapters.Anthropic;

/// <summary>
/// The anthropic_messages model-list reader: <c>GET {base}/v1/models</c> with <c>x-api-key</c> and <c>anthropic-version</c>, paged with
/// <c>after_id</c>. The body is <c>{data:[{id}], has_more, last_id}</c>. Neither method throws: a body of the wrong shape yields <c>false</c>.
/// </summary>
public sealed class AnthropicModelListProtocol : IModelListProtocol
{
    private const string _anthropicVersion = "2023-06-01";
    private const int _pageSize = 1000;

    public string WireName => AnthropicMessagesAdapterComponent.WireName;

    public Uri? BuildPageUri(string baseUrl, string? cursor)
    {
        var uriText = $"{baseUrl}/v1/models?limit={_pageSize}" + (cursor is null ? "" : $"&after_id={Uri.EscapeDataString(cursor)}");
        return Uri.TryCreate(uriText, UriKind.Absolute, out var uri) ? uri : null;
    }

    public void ApplyHeaders(HttpRequestMessage request, string? key)
    {
        if (!string.IsNullOrEmpty(key))
        {
            request.Headers.TryAddWithoutValidation("x-api-key", key);
        }

        request.Headers.TryAddWithoutValidation("anthropic-version", _anthropicVersion);
    }

    public bool TryReadPage(string body, out ModelListPage page)
    {
        page = new ModelListPage([], null);
        if (!TryRoot(body, "data", out var data, out var root))
        {
            return false;
        }

        var ids = Collect(data, "id");
        var hasMore = root.TryGetProperty("has_more", out var more) && more.ValueKind == JsonValueKind.True;
        string? last = root.TryGetProperty("last_id", out var lastId) && lastId.ValueKind == JsonValueKind.String ? lastId.GetString() : null;
        page = new ModelListPage(ids, hasMore && !string.IsNullOrEmpty(last) ? last : null);
        return true;
    }

    private static bool TryRoot(string json, string arrayName, out JsonElement array, out JsonElement root)
    {
        array = default;
        root = default;
        if (string.IsNullOrWhiteSpace(json))
        {
            return false;
        }

        try
        {
            // The document is cloned so the elements outlive the parse scope.
            using var document = JsonDocument.Parse(json);
            root = document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return false;
        }

        return root.ValueKind == JsonValueKind.Object
            && root.TryGetProperty(arrayName, out array)
            && array.ValueKind == JsonValueKind.Array;
    }

    private static List<string> Collect(JsonElement array, string property)
    {
        var ids = new List<string>(array.GetArrayLength());
        foreach (var row in array.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object
                || !row.TryGetProperty(property, out var value)
                || value.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            var text = value.GetString();
            if (!string.IsNullOrWhiteSpace(text))
            {
                ids.Add(text);
            }
        }

        return ids;
    }
}
