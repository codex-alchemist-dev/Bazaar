using System.Net.Http.Headers;
using System.Text.Json;
using Bazaar.Server.Gateway.Catalogue;

namespace Bazaar.Server.Gateway.Adapters.OpenAi;

/// <summary>
/// The openai_chat model-list reader: <c>GET {base}/models</c> with a bearer key. The list is not paged, so the cursor is ignored. The body is
/// an object with a <c>data</c> array whose rows carry a string <c>id</c>; rows without a usable id are skipped. Neither method throws: a body of
/// the wrong shape yields <c>false</c>. FreeLLMAPI and other OpenAI-compatible providers use this wire, so they are covered here too.
/// </summary>
public sealed class OpenAiModelListProtocol : IModelListProtocol
{
    public string WireName => OpenAiChatAdapterComponent.WireName;

    public Uri? BuildPageUri(string baseUrl, string? cursor)
    {
        return Uri.TryCreate($"{baseUrl}/models", UriKind.Absolute, out var uri) ? uri : null;
    }

    public void ApplyHeaders(HttpRequestMessage request, string? key)
    {
        if (!string.IsNullOrEmpty(key))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        }
    }

    public bool TryReadPage(string body, out ModelListPage page)
    {
        page = new ModelListPage([], null);
        if (!TryParseIds(body, out var ids))
        {
            return false;
        }

        page = new ModelListPage(ids, null);
        return true;
    }

    private static bool TryParseIds(string json, out IReadOnlyList<string> ids)
    {
        ids = [];
        if (string.IsNullOrWhiteSpace(json))
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("data", out var data)
                || data.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            var list = new List<string>(data.GetArrayLength());
            foreach (var row in data.EnumerateArray())
            {
                if (row.ValueKind == JsonValueKind.Object
                    && row.TryGetProperty("id", out var id)
                    && id.ValueKind == JsonValueKind.String
                    && !string.IsNullOrWhiteSpace(id.GetString()))
                {
                    list.Add(id.GetString()!);
                }
            }

            ids = list;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
