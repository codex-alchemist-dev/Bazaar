using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Cdax.Notifications;

namespace Bazaar.Server.Notifications.Fcm;

/// <summary>
/// Gets OAuth2 access tokens for the FCM scope with the service-account JWT bearer grant (RFC 7523). A token is cached until
/// 60 seconds before it expires, and concurrent callers share one token request.
/// </summary>
internal sealed class FcmAccessTokenSource(ServiceAccount account, HttpClient http, TimeProvider clock) : IDisposable
{
    /// <summary>The OAuth2 scope the FCM HTTP v1 API requires.</summary>
    public const string Scope = "https://www.googleapis.com/auth/firebase.messaging";

    /// <summary>The grant type of a signed JWT assertion.</summary>
    public const string JwtBearerGrant = "urn:ietf:params:oauth:grant-type:jwt-bearer";

    private static readonly TimeSpan _refreshMargin = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan _assertionLifetime = TimeSpan.FromHours(1);

    private readonly ServiceAccount _account = account;
    private readonly HttpClient _http = http;
    private readonly TimeProvider _clock = clock;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private CachedToken? _cached;

    /// <summary>Returns a valid access token, requesting a new one when the cached token is missing or near expiry.</summary>
    /// <param name="ct">A token that cancels the request.</param>
    public async Task<string> GetTokenAsync(string key, CancellationToken ct)
    {
        var current = Volatile.Read(ref _cached);
        if (IsFresh(current))
        {
            return current!.Value;
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            current = Volatile.Read(ref _cached);
            if (IsFresh(current))
            {
                return current!.Value;
            }

            var fresh = await RequestTokenAsync(key, ct).ConfigureAwait(false);
            Volatile.Write(ref _cached, fresh);
            return fresh.Value;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Drops the cached token, so the next caller requests a new one.</summary>
    public void Invalidate() => Volatile.Write(ref _cached, null);

    /// <inheritdoc />
    public void Dispose() => _gate.Dispose();

    private bool IsFresh(CachedToken? token) => token is not null && _clock.GetUtcNow() < token.ExpiresAt - _refreshMargin;

    private async Task<CachedToken> RequestTokenAsync(string key, CancellationToken ct)
    {
        var assertion = BuildAssertion();
        using var content = new FormUrlEncodedContent(
        [
            new KeyValuePair<string, string>("grant_type", JwtBearerGrant),
            new KeyValuePair<string, string>("assertion", assertion),
        ]);
        using var request = new HttpRequestMessage(HttpMethod.Post, _account.TokenUri) { Content = content };
        using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        if (response.RequestMessage?.RequestUri != _account.TokenUri)
        {
            throw new DeliveryFailedException(new DeliveryFailure(
                key,
                "The FCM access token request was redirected and refused.",
                Retryable: false,
                RetryAfter: null));
        }

        if (!response.IsSuccessStatusCode)
        {
            throw TokenFailure(key, response);
        }

        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return ParseToken(key, body);
    }

    private string BuildAssertion()
    {
        var now = _clock.GetUtcNow();
        var header = Base64UrlEncode("{\"alg\":\"RS256\",\"typ\":\"JWT\"}"u8);
        var payload = Base64UrlEncode(WriteClaims(now));
        var signingInput = header + "." + payload;

        using var rsa = RSA.Create();
        rsa.ImportFromPem(_account.PrivateKeyPem);
        var signature = rsa.SignData(Encoding.ASCII.GetBytes(signingInput), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return signingInput + "." + Base64UrlEncode(signature);
    }

    private byte[] WriteClaims(DateTimeOffset now)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("iss", _account.ClientEmail);
            writer.WriteString("scope", Scope);
            writer.WriteString("aud", _account.TokenUri.AbsoluteUri);
            writer.WriteNumber("iat", now.ToUnixTimeSeconds());
            writer.WriteNumber("exp", now.Add(_assertionLifetime).ToUnixTimeSeconds());
            writer.WriteEndObject();
        }

        return buffer.ToArray();
    }

    private CachedToken ParseToken(string key, string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.TryGetProperty("access_token", out var token)
                && token.ValueKind == JsonValueKind.String
                && !string.IsNullOrEmpty(token.GetString())
                && root.TryGetProperty("expires_in", out var expiresIn)
                && expiresIn.ValueKind == JsonValueKind.Number
                && expiresIn.TryGetInt64(out var seconds))
            {
                return new CachedToken(token.GetString()!, _clock.GetUtcNow().AddSeconds(seconds));
            }
        }
        catch (JsonException)
        {
            // Handled below: a malformed token response is a non-retryable failure.
        }

        throw new DeliveryFailedException(new DeliveryFailure(
            key,
            "The FCM access token response was malformed.",
            Retryable: false,
            RetryAfter: null));
    }

    private DeliveryFailedException TokenFailure(string key, HttpResponseMessage response)
    {
        var status = response.StatusCode;
        if (status is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            return new DeliveryFailedException(new DeliveryFailure(
                key,
                "The FCM credential was refused.",
                Retryable: false,
                RetryAfter: null));
        }

        var retryable = status == HttpStatusCode.TooManyRequests || (int)status >= 500;
        return new DeliveryFailedException(new DeliveryFailure(
            key,
            "The FCM access token request failed.",
            retryable,
            RetryAfter: retryable ? FcmResponses.RetryAfterOf(response.Headers.RetryAfter, _clock.GetUtcNow()) : null));
    }

    private static string Base64UrlEncode(ReadOnlySpan<byte> bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private sealed record CachedToken(string Value, DateTimeOffset ExpiresAt);
}
