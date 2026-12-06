using System.Buffers.Text;
using System.Text.Json;

namespace Bazaar.Server.ExportFramework;

/// <summary>
/// The reference a round-trip export carries (doc 76 section 6.3). It is only a reference: the base values live on the server in the
/// snapshot, so a hand-edited file cannot forge its own base. The reference is signed with the instance export key, which only the
/// Identity Service holds (<see cref="ISnapshotSigner"/>).
/// </summary>
/// <param name="TokenId">The token id; the snapshot row's <c>token_id</c>.</param>
/// <param name="RunId">The export run that issued it.</param>
/// <param name="ProviderId">The provider that wrote the file.</param>
/// <param name="IssuedAt">When it was issued.</param>
/// <param name="ExpiresAt">When it stops being accepted (<c>export.round_trip_token_ttl_days</c>).</param>
public sealed record RoundTripToken(Guid TokenId, string RunId, string ProviderId, DateTimeOffset IssuedAt, DateTimeOffset ExpiresAt);

/// <summary>The result of signing: a signature, or an error code. A signer that cannot sign says so; it never returns a fake signature.</summary>
public readonly record struct SignatureResult(bool Ok, byte[]? Signature, string? ErrorCode)
{
    /// <summary>A successful signature.</summary>
    public static SignatureResult Success(byte[] signature) => new(true, signature, null);

    /// <summary>A refusal with a code.</summary>
    public static SignatureResult Failed(string errorCode) => new(false, null, errorCode);
}

/// <summary>
/// The signing port (doc 76 section 6.3, doc 14 seam). The Identity Service implements it with the instance export key; Export and
/// Reimport only call it. When no implementation is registered the fail-closed <see cref="NullSnapshotSigner"/> applies: nothing signs and nothing verifies.
/// </summary>
public interface ISnapshotSigner
{
    /// <summary>Signs <paramref name="payload"/>.</summary>
    ValueTask<SignatureResult> SignAsync(ReadOnlyMemory<byte> payload, CancellationToken ct);

    /// <summary>True only when <paramref name="signature"/> is a valid signature of <paramref name="payload"/> under the instance export key.</summary>
    ValueTask<bool> VerifyAsync(ReadOnlyMemory<byte> payload, ReadOnlyMemory<byte> signature, CancellationToken ct);
}

/// <summary>The signer used when the Identity Service has not supplied one: it signs nothing and verifies nothing (fail closed).</summary>
public sealed class NullSnapshotSigner : ISnapshotSigner
{
    /// <summary>The shared instance.</summary>
    public static NullSnapshotSigner Instance { get; } = new();

    /// <summary>The code of <see cref="SignatureResult.ErrorCode"/> when no signer is available.</summary>
    public const string SignerUnavailable = "signer_unavailable";

    /// <inheritdoc />
    public ValueTask<SignatureResult> SignAsync(ReadOnlyMemory<byte> payload, CancellationToken ct) =>
        ValueTask.FromResult(SignatureResult.Failed(SignerUnavailable));

    /// <inheritdoc />
    public ValueTask<bool> VerifyAsync(ReadOnlyMemory<byte> payload, ReadOnlyMemory<byte> signature, CancellationToken ct) =>
        ValueTask.FromResult(false);
}

/// <summary>The outcome of checking a token text.</summary>
public readonly record struct TokenVerification(bool Ok, RoundTripToken? Token, string? ErrorCode)
{
    /// <summary>Not a token at all, or damaged.</summary>
    public const string Malformed = "token_malformed";

    /// <summary>The signature does not match, or no signer could check it.</summary>
    public const string SignatureInvalid = "token_signature_invalid";

    /// <summary>The token is past its expiry.</summary>
    public const string Expired = "token_expired";

    /// <summary>The file carried no token (stripped).</summary>
    public const string Missing = "token_missing";
}

/// <summary>
/// Writes and reads the token text <c>v1.&lt;payload&gt;.&lt;signature&gt;</c> (both parts base64url, payload is compact JSON). Pure apart
/// from the signer call; the same codec serves every provider and Reimport, so a token means one thing everywhere.
/// </summary>
public static class RoundTripTokenCodec
{
    private const string _version = "v1";

    /// <summary>Signs <paramref name="token"/> and returns its text, or the signer's failure.</summary>
    public static async ValueTask<(string? Text, string? ErrorCode)> IssueAsync(RoundTripToken token, ISnapshotSigner signer, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(token);
        ArgumentNullException.ThrowIfNull(signer);
        var payload = Encode(token);
        SignatureResult signed;
        try
        {
            signed = await signer.SignAsync(payload, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return (null, NullSnapshotSigner.SignerUnavailable);
        }

        if (!signed.Ok || signed.Signature is not { Length: > 0 } signature)
        {
            return (null, signed.ErrorCode ?? NullSnapshotSigner.SignerUnavailable);
        }

        return ($"{_version}.{Base64Url.EncodeToString(payload)}.{Base64Url.EncodeToString(signature)}", null);
    }

    /// <summary>
    /// Checks a token text: shape, then signature, then expiry. A null or empty text is <see cref="TokenVerification.Missing"/>. A signer
    /// that throws counts as a failed signature, never as a pass.
    /// </summary>
    public static async ValueTask<TokenVerification> VerifyAsync(string? text, ISnapshotSigner signer, DateTimeOffset now, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(signer);
        if (string.IsNullOrEmpty(text))
        {
            return new TokenVerification(false, null, TokenVerification.Missing);
        }

        var parts = text.Split('.');
        if (parts.Length != 3 || parts[0] != _version || !Base64Url.IsValid(parts[1]) || !Base64Url.IsValid(parts[2]))
        {
            return new TokenVerification(false, null, TokenVerification.Malformed);
        }

        var payload = Base64Url.DecodeFromChars(parts[1]);
        var signature = Base64Url.DecodeFromChars(parts[2]);
        var token = Decode(payload);
        if (token is null)
        {
            return new TokenVerification(false, null, TokenVerification.Malformed);
        }

        bool valid;
        try
        {
            valid = await signer.VerifyAsync(payload, signature, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            valid = false;
        }

        if (!valid)
        {
            return new TokenVerification(false, null, TokenVerification.SignatureInvalid);
        }

        return now >= token.ExpiresAt
            ? new TokenVerification(false, null, TokenVerification.Expired)
            : new TokenVerification(true, token, null);
    }

    /// <summary>The compact JSON payload that is signed.</summary>
    public static byte[] Encode(RoundTripToken token)
    {
        ArgumentNullException.ThrowIfNull(token);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("id", token.TokenId);
            writer.WriteString("run", token.RunId);
            writer.WriteString("provider", token.ProviderId);
            writer.WriteNumber("iat", token.IssuedAt.ToUnixTimeSeconds());
            writer.WriteNumber("exp", token.ExpiresAt.ToUnixTimeSeconds());
            writer.WriteEndObject();
        }

        return stream.ToArray();
    }

    /// <summary>Reads a payload, or null when it is not a token payload. Does not check the signature.</summary>
    public static RoundTripToken? Decode(ReadOnlySpan<byte> payload)
    {
        try
        {
            var reader = new Utf8JsonReader(payload);
            using var doc = JsonDocument.ParseValue(ref reader);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("id", out var id) || !id.TryGetGuid(out var tokenId)
                || !root.TryGetProperty("run", out var run) || run.GetString() is not { Length: > 0 } runId
                || !root.TryGetProperty("provider", out var provider) || provider.GetString() is not { Length: > 0 } providerId
                || !root.TryGetProperty("iat", out var iat) || !iat.TryGetInt64(out var issued)
                || !root.TryGetProperty("exp", out var exp) || !exp.TryGetInt64(out var expires))
            {
                return null;
            }

            return new RoundTripToken(tokenId, runId, providerId, DateTimeOffset.FromUnixTimeSeconds(issued), DateTimeOffset.FromUnixTimeSeconds(expires));
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentOutOfRangeException or FormatException)
        {
            return null;
        }
    }
}
