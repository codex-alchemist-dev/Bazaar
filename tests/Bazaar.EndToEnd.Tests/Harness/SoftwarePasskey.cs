using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Bazaar.EndToEnd.Tests.Harness;

/// <summary>
/// A software WebAuthn authenticator for the harness (ES256, attestation <c>none</c>, user presence and verification set). It plays the
/// browser and the platform key for the passkey ceremony of doc 32 section 4, because no browser runs in CI. The server verifies it
/// exactly as it would a real one: challenge, origin, relying-party id hash, flags, signature and counter.
/// </summary>
public sealed class SoftwarePasskey
{
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private uint _counter;

    public byte[] CredentialId { get; } = RandomNumberGenerator.GetBytes(32);

    /// <summary>The <c>navigator.credentials.create</c> reply for <paramref name="challenge"/>.</summary>
    public string Attest(string challenge, string origin, string rpId)
    {
        var p = _key.ExportParameters(false);
        var authData = new List<byte>();
        authData.AddRange(SHA256.HashData(Encoding.UTF8.GetBytes(rpId)));
        authData.Add(0x01 | 0x04 | 0x40);
        authData.AddRange(new byte[4]);
        authData.AddRange(new byte[16]);
        authData.AddRange([(byte)(CredentialId.Length >> 8), (byte)CredentialId.Length]);
        authData.AddRange(CredentialId);
        authData.AddRange([0xA5, 0x01, 0x02, 0x03, 0x26, 0x20, 0x01, 0x21, 0x58, 0x20]);
        authData.AddRange(p.Q.X!);
        authData.AddRange([0x22, 0x58, 0x20]);
        authData.AddRange(p.Q.Y!);

        var att = new List<byte> { 0xA3 };
        att.AddRange(Text("fmt"));
        att.AddRange(Text("none"));
        att.AddRange(Text("attStmt"));
        att.Add(0xA0);
        att.AddRange(Text("authData"));
        att.AddRange(Head(2, [.. authData]));
        return Serialize(ClientData("webauthn.create", challenge, origin), [.. att], null, null);
    }

    /// <summary>The <c>navigator.credentials.get</c> reply for <paramref name="challenge"/>; the signature counter rises by one each call.</summary>
    public string Assert(string challenge, string origin, string rpId)
    {
        var authData = new byte[37];
        SHA256.HashData(Encoding.UTF8.GetBytes(rpId), authData);
        authData[32] = 0x01 | 0x04;
        BinaryPrimitives.WriteUInt32BigEndian(authData.AsSpan(33), ++_counter);
        var clientData = ClientData("webauthn.get", challenge, origin);
        var signed = new byte[authData.Length + 32];
        authData.CopyTo(signed, 0);
        SHA256.HashData(clientData, signed.AsSpan(authData.Length));
        var signature = _key.SignData(signed, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        return Serialize(clientData, null, authData, signature);
    }

    private string Serialize(byte[] clientData, byte[]? attestation, byte[]? authData, byte[]? signature) =>
        JsonSerializer.Serialize(new
        {
            id = Base64Url(CredentialId),
            rawId = Base64Url(CredentialId),
            type = "public-key",
            response = attestation is not null
                ? (object)new { clientDataJSON = Base64Url(clientData), attestationObject = Base64Url(attestation) }
                : new { clientDataJSON = Base64Url(clientData), authenticatorData = Base64Url(authData!), signature = Base64Url(signature!) },
        });

    private static byte[] ClientData(string type, string challenge, string origin) =>
        JsonSerializer.SerializeToUtf8Bytes(new { type, challenge, origin, crossOrigin = false });

    private static string Base64Url(ReadOnlySpan<byte> bytes) => System.Buffers.Text.Base64Url.EncodeToString(bytes);

    private static byte[] Text(string s) => Head(3, Encoding.UTF8.GetBytes(s));

    private static byte[] Head(int major, byte[] payload)
    {
        var len = payload.Length;
        List<byte> head = len < 24 ? [(byte)((major << 5) | len)]
            : len < 256 ? [(byte)((major << 5) | 24), (byte)len]
            : [(byte)((major << 5) | 25), (byte)(len >> 8), (byte)len];
        head.AddRange(payload);
        return [.. head];
    }
}
