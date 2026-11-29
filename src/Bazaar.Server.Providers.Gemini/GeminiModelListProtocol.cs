using System.Net.Http.Headers;
using System.Text.Json;
using Bazaar.Server.Gateway.Catalogue;

namespace Bazaar.Server.Gateway.Adapters.Gemini;

/// <summary>
/// The gemini_generate_content model-list reader: <c>GET {base}/models</c> with <c>x-goog-api-key</c>, paged with <c>pageToken</c>.
/// The body is <c>{models:[{name:"models/x"}], nextPageToken}</c>; the <c>models/</c> prefix is removed because the gateway names a Gemini
/// model without it. Neither method throws: a body of the wrong shape yields <c>false</c>.
/// </summary>
public sealed class GeminiModelListProtocol : IModelListProtocol
{
    private const string _geminiPrefix = "models/";
    private const int _pageSize = 1000;

    public string WireName => GeminiGenerateContentAdapterComponent.WireName;

    public Uri? BuildPageUri(string baseUrl, string? cursor)
    {
        var uriText = $"{baseUrl}/models?pageSize={_pageSize}" + (cursor is null ? "" : $"&pageToken={Uri.EscapeDataString(cursor)}");
        return Uri.TryCreate(uriText, UriKind.Absolute, out var uri) ? uri : null;
    }

    public void ApplyHeaders(HttpRequestMessage request, string? key)
    {
        if (!string.IsNullOrEmpty(key))
        {
            request.Headers.TryAddWithoutValidation("x-goog-api-key", key);
        }
    }

    public bool TryReadPage(string body, out ModelListPage page)
    {
        page = new ModelListPage([], null);
        if (!TryRoot(body, "models", out var models, out var root))
        {
            return false;
        }

        var ids = Collect(models, "name", stripPrefix: true);
        string? next = root.TryGetProperty("nextPageToken", out var token) && token.ValueKind == JsonValueKind.String ? token.GetString() : null;
        page = new ModelListPage(ids, string.IsNullOrEmpty(next) ? null : next);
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

    private static List<string> Collect(JsonElement array, string property, bool stripPrefix)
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
            if (stripPrefix && text is not null && text.StartsWith(_geminiPrefix, StringComparison.Ordinal))
            {
                text = text[_geminiPrefix.Length..];
            }

            if (!string.IsNullOrWhiteSpace(text))
            {
                ids.Add(text);
            }
        }

        return ids;
    }
}
