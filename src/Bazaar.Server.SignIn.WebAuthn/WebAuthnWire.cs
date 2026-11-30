using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Bazaar.WebAuthn.Parsing;

namespace Bazaar.Server.SignIn.WebAuthn;

/// <summary>The JSON the sign-in page sends for an assertion (<c>signin.js</c>): base64url fields, no padding.</summary>
internal sealed record AssertionEnvelope(string? Id, string? RawId, string? Type, AssertionResponse? Response);

internal sealed record AssertionResponse(string? ClientDataJSON, string? AuthenticatorData, string? Signature, string? UserHandle);

/// <summary>The JSON a registration client sends: the credential id and the attestation object, base64url.</summary>
internal sealed record AttestationEnvelope(string? Id, string? RawId, string? Type, AttestationResponse? Response);

internal sealed record AttestationResponse(string? ClientDataJSON, string? AttestationObject);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = false)]
[JsonSerializable(typeof(AssertionEnvelope))]
[JsonSerializable(typeof(AttestationEnvelope))]
internal sealed partial class WebAuthnJson : JsonSerializerContext;

internal static class WebAuthnWire
{
    public const int MaxEnvelopeChars = 16 * 1024;
    public const int MaxClientDataBytes = WebAuthnClientData.MaxLength;

    public static byte[]? Decode(string? value, int maxBytes)
    {
        if (string.IsNullOrEmpty(value) || value.Length > (maxBytes * 4 / 3) + 4)
        {
            return null;
        }

        try
        {
            return Base64Url.DecodeFromChars(value);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    public static string Encode(ReadOnlySpan<byte> bytes) => Base64Url.EncodeToString(bytes);

    /// <summary>
    /// Checks the collected client data against the ceremony: type, the challenge the server issued, an allowed origin and no
    /// cross-origin framing. The parse is the shared <see cref="WebAuthnClientData"/>; the challenge is compared as decoded bytes
    /// in constant time.
    /// </summary>
    public static bool ClientDataValid(byte[] clientDataJson, string expectedType, string expectedChallenge, WebAuthnOptions options)
    {
        if (!WebAuthnClientData.TryParse(clientDataJson, out var data) || data is null || data.Type != expectedType || !options.IsOriginAllowed(data.Origin))
        {
            return false;
        }

        var expected = Decode(expectedChallenge, 64);
        return expected is { Length: >= WebAuthnClientData.MinChallengeLength } && CryptographicOperations.FixedTimeEquals(expected, data.Challenge);
    }
}
