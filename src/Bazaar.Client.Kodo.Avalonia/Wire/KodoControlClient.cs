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
/// the Responder, which owns approval and step-up. A press carries a new idempotency key, and the same key is resent for that control
/// until the server accepts it, so the owner's approval of a pending request is consumed by the next press (doc 46 section 14.6) and a
/// resend after a dropped answer is safe. Every failure comes back as a result, never as an exception into the view.
/// </summary>
public sealed class KodoControlClient(Func<HttpClient> http)
{
    private readonly Dictionary<KodoControl, string> _pendingKeys = [];

    /// <summary>A client for the server in effect for this head.</summary>
    public static KodoControlClient ForCurrentServer() => new(() => ClientServer.Current.CreateHttpClient());

    /// <summary>Sends one control request.</summary>
    public async Task<KodoControlResult> SendAsync(KodoControl control, CancellationToken ct)
    {
        try
        {
            using HttpClient client = http();
            using var request = new HttpRequestMessage(HttpMethod.Post, "api/kodo/v1/controls/" + KodoStatusMapper.WireName(control)) { Content = new StringContent(string.Empty) };
            request.Headers.Add("Idempotency-Key", KeyFor(control));
            using HttpResponseMessage response = await client.SendAsync(request, ct).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.Accepted)
            {
                Forget(control);
            }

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

    private string KeyFor(KodoControl control)
    {
        lock (_pendingKeys)
        {
            if (!_pendingKeys.TryGetValue(control, out string? key))
            {
                key = Guid.NewGuid().ToString("N");
                _pendingKeys[control] = key;
            }

            return key;
        }
    }

    private void Forget(KodoControl control)
    {
        lock (_pendingKeys)
        {
            _pendingKeys.Remove(control);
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
