using System.Text.Json;

namespace Bazaar.Server.CredentialBroker.Wag;

/// <summary>
/// The RFC 7523 token request over an <see cref="HttpClient"/> (doc 97 item 3). It sends <c>grant_type</c>, <c>assertion</c> and
/// <c>resource</c> as a form POST, sends no client credentials, and reads only <c>access_token</c>, <c>expires_in</c> and
/// <c>token_type</c>. The endpoint must be https, or loopback http when the operator set <see cref="WagOptions.AllowLoopbackHttp"/>; a <c>refresh_token</c> is ignored and never returned (the draft says the AS must not issue one). A response with no
/// <c>access_token</c> is refused. Neither the assertion nor the token is logged or put in an error text.
/// </summary>
public sealed class WagTokenClient(HttpClient http, bool allowLoopbackHttp = false) : IWagTokenClient
{
    private const int _maxBodyBytes = 64 * 1024;
    private const int _maxTextLength = 512;

    /// <inheritdoc />
    public async ValueTask<WagTokenResult> RequestTokenAsync(WagTokenRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!EndpointAllowed(request.TokenEndpoint) || string.IsNullOrWhiteSpace(request.Assertion))
        {
            return new WagTokenResult { Failure = WagTokenFailure.InvalidRequest };
        }

        var form = new List<KeyValuePair<string, string>>
        {
            new("grant_type", WagConstants.JwtBearerGrantType),
            new("assertion", request.Assertion),
        };
        if (!string.IsNullOrEmpty(request.Resource))
        {
            form.Add(new("resource", request.Resource));
        }

        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, request.TokenEndpoint) { Content = new FormUrlEncodedContent(form) };
            message.Headers.Accept.ParseAdd("application/json");
            using var response = await http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            var body = await ReadBoundedAsync(response, ct).ConfigureAwait(false);
            return Parse(status, body);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return new WagTokenResult { Failure = WagTokenFailure.Transport };
        }
    }

    // https always; plain http only to a loopback IP literal, and only when the operator allowed it (never a name such as localhost).
    private bool EndpointAllowed(Uri endpoint) =>
        endpoint.IsAbsoluteUri
        && endpoint.UserInfo.Length == 0
        && (endpoint.Scheme == Uri.UriSchemeHttps
            || (allowLoopbackHttp
                && endpoint.Scheme == Uri.UriSchemeHttp
                && System.Net.IPAddress.TryParse(endpoint.IdnHost, out var ip)
                && System.Net.IPAddress.IsLoopback(ip)));

    private static async Task<byte[]> ReadBoundedAsync(HttpResponseMessage response, CancellationToken ct)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(chunk, ct).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > _maxBodyBytes)
            {
                throw new IOException("The token response is too large.");
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    private static WagTokenResult Parse(int status, byte[] body)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(body);
        }
        catch (JsonException)
        {
            return new WagTokenResult { Failure = WagTokenFailure.MalformedResponse, HttpStatus = status };
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return new WagTokenResult { Failure = WagTokenFailure.MalformedResponse, HttpStatus = status };
            }

            var error = Text(root, "error");
            if (error is not null || status is < 200 or >= 300)
            {
                if (error is null)
                {
                    return new WagTokenResult { Failure = WagTokenFailure.MalformedResponse, HttpStatus = status };
                }

                return new WagTokenResult
                {
                    Failure = WagTokenFailure.OAuthError,
                    Error = error,
                    ErrorDescription = Text(root, "error_description"),
                    ErrorUri = Text(root, "error_uri"),
                    HttpStatus = status,
                };
            }

            var token = Text(root, "access_token");
            if (string.IsNullOrEmpty(token))
            {
                return new WagTokenResult { Failure = WagTokenFailure.MalformedResponse, HttpStatus = status };
            }

            int? expires = root.TryGetProperty("expires_in", out var e) && e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out var seconds) && seconds > 0
                ? seconds
                : null;
            return new WagTokenResult { AccessToken = token, ExpiresInSeconds = expires, TokenType = Text(root, "token_type"), HttpStatus = status };
        }
    }

    private static string? Text(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var text = value.GetString();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        // Only the descriptive fields are cut; a token is never truncated.
        return name is "error" or "error_description" or "error_uri" && text.Length > _maxTextLength ? text[.._maxTextLength] : text;
    }
}
