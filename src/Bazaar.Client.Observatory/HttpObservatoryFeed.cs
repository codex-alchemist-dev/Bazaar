using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Bazaar.Client.Abstractions.Server;

namespace Bazaar.Client.Observatory;

/// <summary>
/// Reads the Observatory card over the authenticated HTTP connection: <c>POST /company/observatory</c> with <c>{}</c> answers
/// <c>{ sections: [{ title, items: [{ label, value }] }] }</c> (docs/design/23, Client views). A 404 or 503 means the server has no Observatory,
/// which the pane says in words. Nothing is cached on the device, and a cost the server could not price arrives as text, never as a zero.
/// </summary>
public sealed class HttpObservatoryFeed(HttpClient http, Func<string?> credential) : IObservatoryFeed
{
    /// <summary>Route of the card, as the server maps it.</summary>
    public const string CardPath = "/company/observatory";

    private readonly HttpClient _http = http ?? throw new ArgumentNullException(nameof(http));
    private readonly Func<string?> _credential = credential ?? throw new ArgumentNullException(nameof(credential));

    /// <summary>Creates a feed bound to <paramref name="endpoint"/>. The <paramref name="handler"/> is for tests.</summary>
    public static HttpObservatoryFeed Create(ServerEndpoint endpoint, HttpMessageHandler? handler = null)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        return new HttpObservatoryFeed(endpoint.CreateHttpClient(handler), () => endpoint.Credential);
    }

    public async ValueTask<ObservatorySnapshot> ReadAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, CardPath) { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
            if (_credential() is { Length: > 0 } token)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            }

            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            switch (response.StatusCode)
            {
                case HttpStatusCode.NotFound or HttpStatusCode.ServiceUnavailable:
                    return ObservatorySnapshot.Of(ObservatoryFeedStatus.ModuleAbsent);
                case HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden:
                    return ObservatorySnapshot.Of(ObservatoryFeedStatus.Forbidden);
            }

            if (!response.IsSuccessStatusCode)
            {
                return ObservatorySnapshot.Of(ObservatoryFeedStatus.Unreachable);
            }

            var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            return Parse(bytes) ?? ObservatorySnapshot.Of(ObservatoryFeedStatus.Unreachable);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested && ex is HttpRequestException or InvalidOperationException or JsonException or TaskCanceledException)
        {
            return ObservatorySnapshot.Of(ObservatoryFeedStatus.Unreachable);
        }
    }

    /// <summary>Parses the card body; null when it is not the documented shape.</summary>
    internal static ObservatorySnapshot? Parse(byte[] body)
    {
        using var document = JsonDocument.Parse(body);
        if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("sections", out var sections) || sections.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var result = new List<ObservatorySectionView>();
        foreach (var section in sections.EnumerateArray())
        {
            if (section.ValueKind != JsonValueKind.Object || Text(section, "title") is not { } title || !section.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var rows = new List<ObservatoryRow>();
            foreach (var item in items.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object || Text(item, "label") is not { } label || Text(item, "value") is not { } value)
                {
                    return null;
                }

                rows.Add(new ObservatoryRow(label, value));
            }

            result.Add(new ObservatorySectionView(title, rows));
        }

        return new ObservatorySnapshot(ObservatoryFeedStatus.Available, result);
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
