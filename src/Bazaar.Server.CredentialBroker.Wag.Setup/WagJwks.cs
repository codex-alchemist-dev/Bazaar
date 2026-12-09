using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Cdax.Identity.Signing;

namespace Bazaar.Server.CredentialBroker.Wag.Setup;

/// <summary>
/// Builds the public JWKS an operator pastes into an authorization server (doc 97 item 5, paste-only). The only input is a
/// <see cref="SigningKeyInfo"/>, which holds the public half, so no private material can reach the output. The members are exactly
/// <c>kty</c>, <c>crv</c>, <c>x</c>, <c>y</c>, <c>kid</c>, <c>use</c> and <c>alg</c>; <c>kid</c> is the key version, as the issuer writes it.
/// </summary>
public static class WagJwks
{
    /// <summary>The JWKS document (<c>{"keys":[...]}</c>) for one ES256 public key. Throws <see cref="ArgumentException"/> for any other algorithm.</summary>
    public static string Build(SigningKeyInfo key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (key.Algorithm != SigningAlgorithm.EcdsaP256Sha256)
        {
            throw new ArgumentException("The wag key must be ECDSA P-256.", nameof(key));
        }

        using var ec = ECDsa.Create();
        ec.ImportSubjectPublicKeyInfo(key.PublicKey, out _);
        var point = ec.ExportParameters(false).Q;
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteStartArray("keys");
            w.WriteStartObject();
            w.WriteString("kty", "EC");
            w.WriteString("crv", "P-256");
            w.WriteString("x", Base64Url.EncodeToString(point.X!));
            w.WriteString("y", Base64Url.EncodeToString(point.Y!));
            w.WriteString("kid", KeyId(key));
            w.WriteString("use", "sig");
            w.WriteString("alg", WagConstants.Algorithm);
            w.WriteEndObject();
            w.WriteEndArray();
            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>The <c>kid</c> of a key: its version number as text, the same value the issuer puts in the assertion header.</summary>
    public static string KeyId(SigningKeyInfo key) =>
        key.Version.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
