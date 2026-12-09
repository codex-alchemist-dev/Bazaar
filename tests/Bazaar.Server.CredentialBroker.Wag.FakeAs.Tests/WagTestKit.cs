using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bazaar.Server.CredentialBroker.Wag.FakeAs;

namespace Bazaar.Server.CredentialBroker.Wag.FakeAs.Tests;

/// <summary>A test WIdP: one generated ES256 key and helpers that sign assertions by hand.</summary>
internal sealed class WagIdp : IDisposable
{
    public const string IssuerId = "https://idp.test.example";
    public const string Kid = "wag-test-key-1";

    public WagIdp(ECDsa? key = null)
    {
        Key = key ?? ECDsa.Create(ECCurve.NamedCurves.nistP256);
    }

    public ECDsa Key { get; }

    /// <summary>The public key as a JWK, the form an AS administrator pastes in.</summary>
    public Dictionary<string, object> PublicJwk()
    {
        ECParameters parameters = Key.ExportParameters(includePrivateParameters: false);
        return new Dictionary<string, object>
        {
            ["kty"] = "EC",
            ["crv"] = "P-256",
            ["kid"] = Kid,
            ["alg"] = "ES256",
            ["use"] = "sig",
            ["x"] = Base64Url(parameters.Q.X!),
            ["y"] = Base64Url(parameters.Q.Y!),
        };
    }

    public string JwksJson() => JsonSerializer.Serialize(new Dictionary<string, object> { ["keys"] = new[] { PublicJwk() } });

    public static Dictionary<string, object?> Header() => new()
    {
        ["typ"] = WagProtocol.AssertionType,
        ["alg"] = "ES256",
        ["kid"] = Kid,
    };

    public static Dictionary<string, object?> Claims(string subject, string audience, long issuedAt, long expiresAt, string? scope = null) => new()
    {
        ["iss"] = IssuerId,
        ["sub"] = subject,
        ["aud"] = audience,
        ["iat"] = issuedAt,
        ["exp"] = expiresAt,
        ["jti"] = Guid.NewGuid().ToString("N"),
        ["scope"] = scope,
    };

    public static long Now => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    /// <summary>Builds a compact JWS from the given header and claims, signed with the key (default: this WIdP's key).</summary>
    public string Sign(IDictionary<string, object?> header, IDictionary<string, object?> claims, ECDsa? signingKey = null)
    {
        string headerPart = Base64Url(JsonSerializer.SerializeToUtf8Bytes(header));
        string payloadPart = Base64Url(JsonSerializer.SerializeToUtf8Bytes(claims));
        string signingInput = $"{headerPart}.{payloadPart}";
        byte[] signature = (signingKey ?? Key).SignData(
            Encoding.ASCII.GetBytes(signingInput),
            HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return $"{signingInput}.{Base64Url(signature)}";
    }

    /// <summary>A well-formed assertion for the subject, valid now for the given lifetime.</summary>
    public string Assertion(string subject, string audience, int lifetimeSeconds = 60, string? scope = null)
    {
        long now = Now;
        return Sign(Header(), Claims(subject, audience, now, now + lifetimeSeconds, scope));
    }

    public void Dispose() => Key.Dispose();

    public static string Base64Url(byte[] bytes) => System.Buffers.Text.Base64Url.EncodeToString(bytes);
}

/// <summary>A token-endpoint reply: status plus the parsed JSON body.</summary>
internal sealed record TokenReply(HttpStatusCode Status, IReadOnlyDictionary<string, JsonElement> Body)
{
    public string? Text(string name) =>
        Body.TryGetValue(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    public bool Has(string name) => Body.ContainsKey(name);
}

internal static class WagTokenRequest
{
    public const string ResourceUri = "https://rs.test.example/api";
    public const string AsIssuer = "https://as.test.example";

    public static async Task<TokenReply> PostAsync(
        HttpClient http,
        string? assertion,
        string? resource = ResourceUri,
        string? scope = null,
        string grantType = WagProtocol.JwtBearerGrantType)
    {
        var form = new Dictionary<string, string> { ["grant_type"] = grantType };
        if (assertion is not null)
        {
            form["assertion"] = assertion;
        }

        if (resource is not null)
        {
            form["resource"] = resource;
        }

        if (scope is not null)
        {
            form["scope"] = scope;
        }

        using HttpResponseMessage response = await http.PostAsync("/token", new FormUrlEncodedContent(form));
        string json = await response.Content.ReadAsStringAsync();
        Dictionary<string, JsonElement> body = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;
        return new TokenReply(response.StatusCode, body);
    }

    /// <summary>Policy used by most tests: one trusted WIdP, three allowed scopes, one served resource.</summary>
    public static FakeWagAsOptions Policy(WagIdp idp, bool rejectReplayedJti = true) => new()
    {
        Issuer = AsIssuer,
        TrustedIssuers = [new FakeWagTrustedIssuer(WagIdp.IssuerId, idp.JwksJson())],
        AllowedScopes = new HashSet<string>(StringComparer.Ordinal) { "repo:read", "issues:write" },
        AcceptedResources = [ResourceUri],
        RejectReplayedJti = rejectReplayedJti,
    };
}
