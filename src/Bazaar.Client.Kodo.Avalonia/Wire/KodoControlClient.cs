using System.Net;
using System.Text.Json;
using Bazaar.Client.Abstractions.Server;

namespace Bazaar.Client.Kodo.Wire;

/// <summary>What the server said to a control request.</summary>
/// <param name="Accepted">The Responder took the request. It does not mean the action has finished.</param>
/// <param name="Message">The server's words, or a short reason this client could not ask.</param>
public sealed record KodoControlResult(bool Accepted, string Message);

/// <summary>
/// Sends a control the viewer asked for to the server (<c>POST /api/kodo/v1/controls/{control}</c>, doc 46 sections 14.5 and 15). The
/// client never runs anything and decides nothing: the server checks the caller, that the control is offered and enabled, and hands it to
/// the Responder, which owns approval and step-up. Each request carries a fresh idempotency key, so a resend after a dropped answer
/// is safe. Every failure comes back as a result, never as an exception into the view.
/// </summary>
public sealed class KodoControlClient(Func<HttpClient> http)
{
    /// <summary>A client for the server in effect for this head.</summary>
    public static KodoControlClient ForCurrentServer() => new(() => ClientServer.Current.CreateHttpClient());

    /// <summary>Sends one control request.</summary>
    public async Task<KodoControlResult> SendAsync(KodoControl control, CancellationToken ct)
    {
        try
        {
            using HttpClient client = http();
            using var request = new HttpRequestMessage(HttpMethod.Post, "api/kodo/v1/controls/" + KodoStatusMapper.WireName(control)) { Content = new StringContent(string.Empty) };
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
            using HttpResponseMessage response = await client.SendAsync(request, ct).ConfigureAwait(false);
            string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            string message = Message(body) ?? response.ReasonPhrase ?? response.StatusCode.ToString();
            return response.StatusCode == HttpStatusCode.Accepted
                ? new KodoControlResult(true, message)
                : new KodoControlResult(false, message);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            return new KodoControlResult(false, "Kodo could not be reached.");
        }
    }

    private static string? Message(string body)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(body);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("message", out JsonElement m) && m.ValueKind == JsonValueKind.String
                ? m.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
