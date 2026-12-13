using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Bazaar.Client.Chat.Attachments;

/// <summary>
/// A Vault document preview from <c>GET /vault/search</c> (doc 18) under the viewer's own rights: the search asks for the document's name and
/// the answer is matched on the exact path, so a different document with a similar name is never shown. Null when nothing matches or the
/// viewer may not read it.
/// </summary>
/// <param name="http">Client whose base address is the server origin.</param>
/// <param name="credential">The device bearer token, read per request.</param>
public sealed class HttpVaultDocPreviewSource(HttpClient http, Func<string?> credential) : IVaultDocPreviewSource
{
    private readonly HttpClient _http = http ?? throw new ArgumentNullException(nameof(http));
    private readonly Func<string?> _credential = credential ?? throw new ArgumentNullException(nameof(credential));

    /// <inheritdoc />
    public async Task<string?> PreviewAsync(string path, string? title, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string name = path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? path;
        if (name.EndsWith(".md", StringComparison.OrdinalIgnoreCase)) name = name[..^3];
        string query = string.IsNullOrWhiteSpace(title) ? name.Replace('-', ' ').Replace('_', ' ') : title;

        using var request = new HttpRequestMessage(HttpMethod.Get, $"vault/search?q={Uri.EscapeDataString(query)}&limit={20.ToString(CultureInfo.InvariantCulture)}");
        if (_credential() is { Length: > 0 } token) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK) return null;
        string json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        return Match(json, path);
    }

    /// <summary>The gists of the cards whose path is exactly <paramref name="path"/>, in rank order, joined; null when none.</summary>
    internal static string? Match(string json, string path)
    {
        string wanted = Normalize(path);
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("cards", out JsonElement cards) || cards.ValueKind != JsonValueKind.Array) return null;
            var gists = new List<string>();
            foreach (JsonElement card in cards.EnumerateArray())
            {
                if (card.ValueKind != JsonValueKind.Object) continue;
                if (!card.TryGetProperty("path", out JsonElement p) || p.ValueKind != JsonValueKind.String || Normalize(p.GetString() ?? string.Empty) != wanted) continue;
                if (card.TryGetProperty("gist", out JsonElement g) && g.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(g.GetString()))
                    gists.Add(g.GetString()!.Trim());
                if (gists.Count == 3) break;
            }

            return gists.Count == 0 ? null : string.Join("\n\n", gists);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string Normalize(string path) => path.Replace('\\', '/').TrimStart('/').Trim();
}
