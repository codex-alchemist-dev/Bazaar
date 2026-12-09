using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Bazaar.Server.CredentialBroker.Wag.FakeAs;

/// <summary>Protocol constants from draft-carleton-workload-authz-grant-02 and RFC 7523.</summary>
public static class WagProtocol
{
    public const string JwtBearerGrantType = "urn:ietf:params:oauth:grant-type:jwt-bearer";
    public const string WagProfile = "urn:ietf:params:oauth:grant-profile:wag";
    public const string AssertionType = "oauth-wag+jwt";
    public const string Es256 = "ES256";
    public const string EcKeyType = "EC";
    public const string P256Curve = "P-256";
}

/// <summary>A WAG whose signature and claims passed every check.</summary>
internal sealed record WagAssertion(string Issuer, string Subject, long IssuedAt, long ExpiresAt, string Jti, string? Scope);

/// <summary>A refused assertion. The message says who must act; the error is always invalid_grant here.</summary>
internal sealed class WagRejectedException(string error, string description) : Exception(description)
{
    public string Error { get; } = error;
}

/// <summary>
/// Verifies a WAG as an ES256 JWS under the keys registered for its issuer. Header key material (jwk, jku, x5u, x5c)
/// is never read, so an assertion cannot bring its own key.
/// </summary>
internal static class WagAssertionVerifier
{
    public static WagAssertion Verify(
        string compact,
        FakeWagAsOptions options,
        long nowUnix,
        IReadOnlyCollection<string> acceptedAudiences)
    {
        string[] parts = compact.Split('.');
        if (parts.Length != 3)
        {
            throw Invalid("The assertion is not a three-part compact JWS. Action for the platform that issued it: send a signed JWT.");
        }

        using JsonDocument headerDocument = DecodeJson(parts[0], "header");
        JsonElement header = headerDocument.RootElement;
        if (StringClaim(header, "typ") != WagProtocol.AssertionType)
        {
            throw Invalid($"The assertion typ must be \"{WagProtocol.AssertionType}\". Action for the platform that issued it: set the typ header to that value.");
        }

        if (StringClaim(header, "alg") != WagProtocol.Es256)
        {
            throw Invalid("The assertion alg must be ES256. Action for the platform that issued it: sign with ES256.");
        }

        // Only kid is read from the header. Any other key material in the header is ignored.
        string? kid = StringClaim(header, "kid");

        using JsonDocument payloadDocument = DecodeJson(parts[1], "payload");
        JsonElement payload = payloadDocument.RootElement;
        string issuer = RequiredString(payload, "iss");

        FakeWagTrustedIssuer? trusted = options.TrustedIssuers.FirstOrDefault(
            t => string.Equals(t.Issuer, issuer, StringComparison.Ordinal));
        if (trusted is null)
        {
            throw Invalid("The assertion's issuer is not registered with this authorization server. Action for the authorization server administrator: register the issuer and its JWK Set before use.");
        }

        if (!VerifySignature(trusted.JwksJson, kid, $"{parts[0]}.{parts[1]}", parts[2]))
        {
            throw Invalid("The assertion signature does not verify under the key registered for its issuer. Action for the platform that issued it: sign with the key in the registered JWK Set.");
        }

        string subject = RequiredString(payload, "sub");
        string? audience = payload.TryGetProperty("aud", out JsonElement aud) && aud.ValueKind == JsonValueKind.String
            ? aud.GetString()
            : null;
        if (audience is null || !acceptedAudiences.Contains(audience, StringComparer.Ordinal))
        {
            throw Invalid("The assertion aud must be this authorization server's issuer identifier or its token endpoint, as a single string. Action for the platform that issued it: set aud to that value.");
        }

        string jti = RequiredString(payload, "jti");
        long issuedAt = RequiredLong(payload, "iat");
        long expiresAt = RequiredLong(payload, "exp");
        string? scope = StringClaim(payload, "scope");
        long skew = (long)options.ClockSkew.TotalSeconds;

        if (expiresAt <= issuedAt)
        {
            throw Invalid("The assertion exp must be later than iat. Action for the platform that issued it: fix the lifetime.");
        }

        if (expiresAt - issuedAt > options.MaxAssertionLifetimeSeconds)
        {
            throw Invalid($"The assertion lifetime (exp minus iat) is {expiresAt - issuedAt} seconds, above this authorization server's maximum of {options.MaxAssertionLifetimeSeconds}. Action for the platform that issued it: shorten the lifetime.");
        }

        if (issuedAt > nowUnix + skew)
        {
            throw Invalid("The assertion iat is in the future. Action for the platform that issued it: check its clock.");
        }

        if (nowUnix - skew >= expiresAt)
        {
            throw Invalid("The assertion has expired. Action for the platform that issued it: mint a fresh assertion for each request.");
        }

        return new WagAssertion(issuer, subject, issuedAt, expiresAt, jti, scope);
    }

    private static bool VerifySignature(string jwksJson, string? kid, string signingInput, string signatureSegment)
    {
        byte[] signature;
        try
        {
            signature = Base64Url.DecodeFromChars(signatureSegment);
        }
        catch (FormatException)
        {
            return false;
        }

        byte[] data = Encoding.ASCII.GetBytes(signingInput);
        using JsonDocument jwks = JsonDocument.Parse(jwksJson);
        foreach (JsonElement key in jwks.RootElement.GetProperty("keys").EnumerateArray())
        {
            if (StringClaim(key, "kty") != WagProtocol.EcKeyType || StringClaim(key, "crv") != WagProtocol.P256Curve)
            {
                continue;
            }

            // A kid in the assertion header selects the registered key with that kid. Without one, every registered P-256 key is tried.
            if (kid is not null && StringClaim(key, "kid") != kid)
            {
                continue;
            }

            ECParameters parameters = new()
            {
                Curve = ECCurve.NamedCurves.nistP256,
                Q = new ECPoint
                {
                    X = Base64Url.DecodeFromChars(StringClaim(key, "x") ?? string.Empty),
                    Y = Base64Url.DecodeFromChars(StringClaim(key, "y") ?? string.Empty),
                },
            };

            using ECDsa ecdsa = ECDsa.Create(parameters);
            if (ecdsa.VerifyData(data, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
            {
                return true;
            }
        }

        return false;
    }

    private static JsonDocument DecodeJson(string segment, string name)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(Base64Url.DecodeFromChars(segment));
        }
        catch (Exception exception) when (exception is FormatException or JsonException)
        {
            throw Invalid($"The assertion {name} is not base64url-encoded JSON. Action for the platform that issued it: send a well-formed JWT.");
        }

        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            document.Dispose();
            throw Invalid($"The assertion {name} must be a JSON object. Action for the platform that issued it: send a well-formed JWT.");
        }

        return document;
    }

    private static string? StringClaim(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string RequiredString(JsonElement claims, string name)
    {
        string? value = StringClaim(claims, name);
        return string.IsNullOrEmpty(value)
            ? throw Invalid($"The assertion is missing the {name} claim. Action for the platform that issued it: include {name}.")
            : value;
    }

    private static long RequiredLong(JsonElement claims, string name)
    {
        if (claims.TryGetProperty(name, out JsonElement value)
            && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt64(out long number))
        {
            return number;
        }

        throw Invalid($"The assertion {name} claim must be a NumericDate. Action for the platform that issued it: set {name} to seconds since the epoch.");
    }

    private static WagRejectedException Invalid(string description) => new("invalid_grant", description);
}
