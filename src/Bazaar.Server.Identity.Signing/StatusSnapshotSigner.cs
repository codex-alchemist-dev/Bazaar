using Bazaar.Server.StatusIncidents.Abstractions;
using Cdax.Identity.Signing;

namespace Bazaar.Server.Identity.Signing;

/// <summary>
/// Doc 77 section 7 snapshot signer over Identity's <c>status</c> key (doc 14, PROPOSED). The signature names its algorithm
/// (<c>ecdsa-p256-sha256</c> today) and its key (<c>status-&lt;version&gt;</c>). Any failure is <see cref="SigningUnavailableException"/>, so
/// publishing is refused while signing is on and no other key is ever used.
/// </summary>
public sealed class StatusSnapshotSigner(ISigningKeyService keys) : ISnapshotSigner
{
    /// <summary>The key purpose.</summary>
    public const string Purpose = "status";

    private const string _actor = "status-snapshot-signer";

    /// <inheritdoc />
    public async ValueTask<SnapshotSignature> SignAsync(ReadOnlyMemory<byte> canonicalJson, CancellationToken ct)
    {
        try
        {
            await SigningBootstrap.EnsureAsync(keys, Purpose, _actor, ct).ConfigureAwait(false);
            var result = await keys.SignAsync(Purpose, canonicalJson, _actor, ct).ConfigureAwait(false);
            return new SnapshotSignature($"{Purpose}-{result.Version}", SigningNames.Algorithm(result.Algorithm), result.Signature);
        }
        catch (SigningKeyException ex)
        {
            throw new SigningUnavailableException($"The status signing key refused: {ex.Reason}.");
        }
    }

    /// <inheritdoc />
    public async ValueTask<ReadOnlyMemory<byte>> PublicKeyDocumentAsync(CancellationToken ct)
    {
        try
        {
            await SigningBootstrap.EnsureAsync(keys, Purpose, _actor, ct).ConfigureAwait(false);
            var all = await keys.ListAsync(Purpose, _actor, ct).ConfigureAwait(false);
            using var stream = new MemoryStream();
            using (var w = new System.Text.Json.Utf8JsonWriter(stream))
            {
                w.WriteStartObject();
                w.WriteStartArray("keys");
                foreach (var k in all)
                {
                    w.WriteStartObject();
                    w.WriteString("id", $"{Purpose}-{k.Version}");
                    w.WriteString("alg", SigningNames.Algorithm(k.Algorithm));
                    w.WriteString("public", Convert.ToBase64String(k.PublicKey));
                    w.WriteString("fingerprint", k.Fingerprint);
                    w.WriteBoolean("live", k.IsLive);
                    w.WriteEndObject();
                }

                w.WriteEndArray();
                w.WriteEndObject();
            }

            return new ReadOnlyMemory<byte>(stream.ToArray());
        }
        catch (SigningKeyException ex)
        {
            throw new SigningUnavailableException($"The status signing key refused: {ex.Reason}.");
        }
    }
}
