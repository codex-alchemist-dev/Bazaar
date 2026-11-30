using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Bazaar.Client.Abstractions.Server;
using Bazaar.Client.Chat.Abstractions;

namespace Bazaar.Client.Chat;

/// <summary>
/// Reads one message's edit history from <c>GET gc/{gcId}/messages/{messageId}/versions</c> on the Bazaar server (doc 02, message
/// version history route). 403 and 404 both read as no history (null); the server does not tell a viewer which one it was. Any other
/// non-200 answer throws <see cref="HttpRequestException"/>, a body that is not the documented shape throws <see cref="JsonException"/>,
/// and the caller treats either as no data. The bearer token is read from the endpoint on every request.
/// </summary>
public sealed class HttpMessageHistorySource(HttpClient http, Func<string?> credential) : IMessageHistorySource
{
    private readonly HttpClient _http = http ?? throw new ArgumentNullException(nameof(http));
    private readonly Func<string?> _credential = credential ?? throw new ArgumentNullException(nameof(credential));

    /// <summary>Creates a source bound to <paramref name="endpoint"/>. The <paramref name="handler"/> is for tests; the source owns the client.</summary>
    public static HttpMessageHistorySource Create(ServerEndpoint endpoint, HttpMessageHandler? handler = null)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        var http = handler is null ? endpoint.CreateHttpClient() : new HttpClient(handler) { BaseAddress = endpoint.BaseAddress };
        return new HttpMessageHistorySource(http, () => endpoint.Credential);
    }

    /// <inheritdoc />
    public async Task<MessageHistory?> GetHistoryAsync(Guid gcId, Guid messageId, CancellationToken cancellationToken)
    {
        var path = string.Create(CultureInfo.InvariantCulture, $"gc/{gcId:D}/messages/{messageId:D}/versions");
        using var message = new HttpRequestMessage(HttpMethod.Get, path);
        var token = _credential();
        if (!string.IsNullOrEmpty(token)) message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var response = await _http.SendAsync(message, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden) return null;
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
        var root = document.RootElement;
        var versions = new List<MessageVersion>();
        foreach (var item in root.GetProperty("versions").EnumerateArray())
        {
            versions.Add(new MessageVersion(
                item.GetProperty("versionNo").GetInt32(),
                item.GetProperty("text").GetString() ?? string.Empty,
                item.GetProperty("editedAt").GetDateTimeOffset(),
                item.GetProperty("editorId").GetGuid()));
        }

        return new MessageHistory(root.GetProperty("gcId").GetGuid(), root.GetProperty("messageId").GetGuid(), versions);
    }
}
